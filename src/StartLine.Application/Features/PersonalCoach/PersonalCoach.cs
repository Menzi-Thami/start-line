using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StartLine.Application.Common;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.Account;
using StartLine.Application.Features.Coaching;
using StartLine.Application.Features.MyPlans;
using StartLine.Application.Features.Notifications;
using StartLine.Application.Features.Plans;
using StartLine.Domain.Coaching;
using StartLine.Domain.Notifications;
using StartLine.Domain.Plans;
using StartLine.Domain.Runners;

namespace StartLine.Application.Features.PersonalCoach;

/// <summary>The runs and recovery the coach reads, from the runner's own watch account.</summary>
public sealed record PersonalTrainingData(IReadOnlyList<PersonalRun> Runs, IReadOnlyList<PersonalRecovery> Recovery);

/// <summary>Reads one runner's own watch data for a span of days (both inclusive, the runner's local dates).</summary>
public interface IPersonalTrainingData
{
    Task<PersonalTrainingData> ReadAsync(DateOnly first, DateOnly last, CancellationToken cancellationToken);
}

/// <summary>
/// Who the personal coach is for. It is one runner's own coach: off unless switched on and pointed at their account, and
/// only for an account with private plans turned on.
/// </summary>
public interface IPersonalCoachSettings
{
    bool Enabled { get; }

    Guid? RunnerId { get; }

    /// <summary>Used when the runner hasn't set a max heart rate in Taperday.</summary>
    int? MaxHeartRate { get; }
}

/// <summary>Runs the week's review when it is due. The hosted worker calls it on a timer.</summary>
public interface IPersonalCoach
{
    Task<bool> RunDueAsync(DateTimeOffset now, CancellationToken cancellationToken);
}

/// <summary>
/// Every Sunday evening (the runner's own time), reviews the training week just finished against their current private
/// plan and their optional check-ins, keeps the review for Home with at most one suggested change for the coming week,
/// and sends a push saying it's ready (nothing about the plan travels in the push). It never changes the plan: the runner
/// accepts or declines the suggestion. If the Sunday run hasn't synced by midnight, Monday morning catches up.
/// Claimed per runner and week, so it happens once however many instances run it.
/// </summary>
internal sealed partial class PersonalCoachRunner(
    IApplicationDbContext db,
    IPersonalCoachSettings settings,
    IPersonalTrainingData data,
    NotificationDeliverer deliverer,
    ILogger<PersonalCoachRunner> logger) : IPersonalCoach
{
    /// <summary>The review opens at 21:00 on the runner's Sunday.</summary>
    public const int SundayFromHour = 21;

    /// <summary>A review the Sunday evening couldn't finish is caught up until noon on Monday.</summary>
    public const int LastHour = 11;
    public const int DefaultMaxHeartRate = 190;

    /// <summary>The Monday of the week to review, or null outside Sunday evening and Monday morning.</summary>
    public static DateOnly? WeekDue(Runner runner, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(runner);
        var local = TimeZoneInfo.ConvertTime(now, TimeProviderExtensions.ZoneOf(runner.TimeZone));
        var date = DateOnly.FromDateTime(local.Date);
        return local.DayOfWeek switch
        {
            DayOfWeek.Sunday when local.Hour >= SundayFromHour => date.AddDays(-6),
            DayOfWeek.Monday when local.Hour <= LastHour => date.AddDays(-7),
            _ => null,
        };
    }

    public async Task<bool> RunDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!settings.Enabled || settings.RunnerId is not { } runnerId) return false;
        var runner = await db.Runners.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runnerId, cancellationToken);
        if (runner is not { PrivatePrescriptionsEnabled: true } || WeekDue(runner, now) is not { } week) return false;
        var saved = await db.SavedPlans.AsNoTracking().SingleOrDefaultAsync(p => p.RunnerId == runnerId && p.Status == SavedPlanStatus.Active, cancellationToken);
        if (saved?.Prescription is null) return false;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeProviderExtensions.ZoneOf(runner.TimeZone)).Date);
        var sunday = week.AddDays(6);

        PersonalTrainingData? early = null;
        if (today == sunday)
        {
            // Sunday evening: review only once the week's last planned run is in. Otherwise wait for Monday's catch-up,
            // so a run that hasn't synced yet is never read as missed.
            if (await db.PersonalCoachWeeks.AsNoTracking().AnyAsync(w => w.RunnerId == runnerId && w.WeekStart == week, cancellationToken)) return false;
            early = await data.ReadAsync(week.AddDays(-28), sunday, cancellationToken);
            var lastPlanned = saved.Prescription.Sessions.Where(s => s.Type != SessionType.Strength && s.Date >= week && s.Date <= sunday).Select(s => s.Date).DefaultIfEmpty().Max();
            if (lastPlanned != default && !early.Runs.Any(r => r.Date >= lastPlanned && r.Date <= sunday)) return false;
        }

        if (await ClaimAsync(runnerId, week, now, cancellationToken) is not { } claim)
        {
            // A previous pass may have saved the review but stopped before queuing its push.
            var completed = await db.PersonalCoachWeeks.AsNoTracking()
                .Where(w => w.RunnerId == runnerId && w.WeekStart == week && w.Status == PersonalCoachWeekStatus.Done)
                .Select(w => new { w.SavedPlanId, w.CompletedAt }).SingleOrDefaultAsync(cancellationToken);
            if (completed?.SavedPlanId is { } planId && planId == saved.Id && completed.CompletedAt is { } completedAt)
                await TryNotifyAsync(runnerId, planId, week, completedAt, cancellationToken);
            return false;
        }

        PersonalWeekReview review;
        try
        {
            var read = early ?? await data.ReadAsync(week.AddDays(-28), sunday, cancellationToken);
            var previous = await db.PersonalCoachWeeks.AsNoTracking()
                .Where(w => w.RunnerId == runnerId && w.WeekStart == week.AddDays(-7) && w.Status == PersonalCoachWeekStatus.Done)
                .Select(w => w.Review).SingleOrDefaultAsync(cancellationToken);
            var feedback = await db.SessionCheckIns.AsNoTracking()
                .Where(c => c.SavedPlanId == saved.Id && !c.IsAdditional && c.Date >= week && c.Date <= sunday)
                .Select(c => new PersonalFeedback(c.Date, c.Status == CheckInStatus.Done ? c.Effort : null, c.Pain == PainLevel.ChangedRunning, c.SessionType))
                .ToListAsync(cancellationToken);
            var race = saved.Prescription.Sessions.Single(s => s.Type == SessionType.Race);
            var limits = PersonalCoachLimits.FromMaxHeartRate(runner.MaxHeartRate ?? settings.MaxHeartRate ?? DefaultMaxHeartRate);
            review = Domain.Coaching.PersonalCoach.Review(new PersonalWeekInput(week, today, race.Date, saved.Prescription,
                read.Runs, read.Recovery, limits, ProtectedDates(saved), previous)
            {
                RaceKm = race.DistanceKm,
                Feedback = feedback,
            });

            claim.Complete(saved.Id, review, now);
            await db.SaveChangesAsync(cancellationToken);
            LogReviewed(logger, week, review.Verdict, review.Change.Kind);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            await db.PersonalCoachWeeks
                .Where(w => w.Id == claim.Id && w.Attempts == claim.Attempts && w.Status == PersonalCoachWeekStatus.Reviewing)
                .ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, PersonalCoachWeekStatus.Failed), cancellationToken);
            LogFailed(logger, week, claim.Attempts, e);
            return false;
        }

        await TryNotifyAsync(runnerId, saved.Id, week, now, cancellationToken);
        return true;
    }

    /// <summary>Dates the runner already changed themselves: the coach leaves those sessions alone.</summary>
    internal static HashSet<DateOnly> ProtectedDates(SavedPlan saved) => saved.Adjustments.Select(a => a.Date)
        .Concat(saved.Adjustments.Where(a => a.MovedFrom is not null).Select(a => a.MovedFrom!.Value)).ToHashSet();

    private async Task TryNotifyAsync(Guid runnerId, Guid planId, DateOnly week, DateTimeOffset completedAt, CancellationToken cancellationToken)
    {
        try
        {
            var devices = await db.PushSubscriptions.Where(d => d.RunnerId == runnerId).ToListAsync(cancellationToken);
            foreach (var device in devices)
            {
                // QueueAsync deduplicates by device, kind and week; it can be called again after an interrupted enqueue.
                await deliverer.QueueAsync(device, NotificationKind.CoachReview, planId, week.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    completedAt, completedAt.AddDays(1), cancellationToken);
                await deliverer.FlushAsync(cancellationToken, device.Id);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // A failed push must never hide a finished review or trigger another coaching decision.
            LogNotificationFailed(logger, week, e);
        }
    }

    /// <summary>This runner's review for the week, claimed now; null when it's done, being done, or given up.</summary>
    private async Task<PersonalCoachWeek?> ClaimAsync(Guid runnerId, DateOnly week, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var existing = await db.PersonalCoachWeeks.AsNoTracking().SingleOrDefaultAsync(w => w.RunnerId == runnerId && w.WeekStart == week, cancellationToken);
        if (existing is not null)
        {
            if (!existing.CanRetryAt(now)) return null;
            var attempts = existing.Attempts;
            var status = existing.Status;
            var claimed = await db.PersonalCoachWeeks
                .Where(w => w.Id == existing.Id && w.Status == status && w.Attempts == attempts)
                .ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, PersonalCoachWeekStatus.Reviewing)
                    .SetProperty(w => w.Attempts, attempts + 1).SetProperty(w => w.ClaimedAt, now), cancellationToken);
            return claimed == 0 ? null : await db.PersonalCoachWeeks.SingleOrDefaultAsync(
                w => w.Id == existing.Id && w.Status == PersonalCoachWeekStatus.Reviewing && w.Attempts == attempts + 1, cancellationToken);
        }

        var claim = PersonalCoachWeek.Claim(runnerId, week, now);
        db.PersonalCoachWeeks.Add(claim);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return claim;
        }
        catch (DbUpdateException)
        {
            // Another instance claimed it first (one row per runner and week).
            db.PersonalCoachWeeks.Remove(claim);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Personal coach reviewed the week of {Week}: {Verdict}, suggestion {Change}.")]
    private static partial void LogReviewed(ILogger logger, DateOnly week, PersonalVerdict verdict, CoachChangeKind change);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Personal coach notification for the week of {Week} failed; the review is saved.")]
    private static partial void LogNotificationFailed(ILogger logger, DateOnly week, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Personal coach review for the week of {Week} failed (attempt {Attempt}).")]
    private static partial void LogFailed(ILogger logger, DateOnly week, int attempt, Exception exception);
}

/// <summary>The coach's latest weekly review for Home, its suggestion, and every change the runner has accepted.</summary>
public sealed record PersonalCoachDto(PersonalWeekReview? Latest, IReadOnlyList<PersonalCoachChangeDto> Changes, PersonalCoachSuggestionDto? Suggestion = null);

public sealed record PersonalCoachChangeDto(DateOnly WeekStart, DateTimeOffset At, CoachChangeKind Kind, string Summary);

/// <param name="Status">Pending, Accepted, Declined or Expired (still pending after the week it was for).</param>
public sealed record PersonalCoachSuggestionDto(DateOnly WeekStart, DateOnly ForWeek, CoachChangeKind Kind, string Summary, string Status);

public sealed record GetPersonalCoachQuery : IRequest<PersonalCoachDto>;

/// <summary>Only the runner the coach is for ever sees it; for everyone else it doesn't exist (404).</summary>
internal sealed class GetPersonalCoachHandler(IApplicationDbContext db, CurrentRunner current, IPersonalCoachSettings settings, TimeProvider time)
    : IRequestHandler<GetPersonalCoachQuery, PersonalCoachDto>
{
    internal const string FeedbackChangedMessage = "Your effort or pain feedback no longer supports faster paces. Keep your current paces and review the next coach suggestion.";
    public async Task<PersonalCoachDto> Handle(GetPersonalCoachQuery request, CancellationToken cancellationToken)
    {
        var runner = await current.RequireAsync(cancellationToken);
        if (!settings.Enabled || settings.RunnerId != runner.Id || !runner.PrivatePrescriptionsEnabled)
            throw new NotFoundException("Personal coach", "me");
        return await LoadAsync(db, runner, time, cancellationToken);
    }

    internal static async Task<PersonalCoachDto> LoadAsync(IApplicationDbContext db, Runner runner, TimeProvider time, CancellationToken cancellationToken)
    {
        var plan = await db.SavedPlans.AsNoTracking()
            .SingleOrDefaultAsync(p => p.RunnerId == runner.Id && p.Status == SavedPlanStatus.Active, cancellationToken);
        if (plan?.Prescription is not { } prescription) return new PersonalCoachDto(null, []);
        var latest = await db.PersonalCoachWeeks.AsNoTracking()
            .Where(w => w.RunnerId == runner.Id && w.SavedPlanId == plan.Id && w.Status == PersonalCoachWeekStatus.Done)
            .OrderByDescending(w => w.WeekStart).Select(w => w.Review).FirstOrDefaultAsync(cancellationToken);
        var changes = plan.PrescriptionChanges.Select(c => new PersonalCoachChangeDto(c.WeekStart, c.At, c.Kind, c.Summary)).Reverse().ToList();
        var today = CoachCalls.LocalToday(runner, time);
        var display = latest is null ? null : Domain.Coaching.PersonalCoach.ForDisplay(latest, prescription);
        var suggestion = Suggestion(latest, today);
        if (suggestion?.Status == "Pending" && latest?.Change is { Kind: CoachChangeKind.Paces, PaceShiftSeconds: > 0 }
            && await FeedbackBlocksProgressionAsync(db, plan, latest.WeekStart, today, cancellationToken))
        {
            suggestion = suggestion with { Status = "NeedsReview", Summary = FeedbackChangedMessage };
            display = display! with { Verdict = PersonalVerdict.Hold, Change = CoachChange.None };
        }
        return new PersonalCoachDto(display, changes, suggestion);
    }

    internal static async Task<bool> FeedbackBlocksProgressionAsync(IApplicationDbContext db, SavedPlan saved, DateOnly from, DateOnly today,
        CancellationToken cancellationToken)
    {
        var feedback = await db.SessionCheckIns.AsNoTracking()
            .Where(c => c.SavedPlanId == saved.Id && !c.IsAdditional && c.Date >= from && c.Date <= today)
            .Select(c => new PersonalFeedback(c.Date, c.Status == CheckInStatus.Done ? c.Effort : null,
                c.Pain == PainLevel.ChangedRunning, c.SessionType)).ToListAsync(cancellationToken);
        return Domain.Coaching.PersonalCoach.FeedbackBlocksProgression(saved.Prescription!, feedback);
    }

    internal static PersonalCoachSuggestionDto? Suggestion(PersonalWeekReview? review, DateOnly today) =>
        review is null || review.Suggestion == CoachSuggestionStatus.None || review.Change.Kind == CoachChangeKind.None ? null
            : new PersonalCoachSuggestionDto(review.WeekStart, review.TargetWeek, review.Change.Kind, review.Change.Summary,
                review.Suggestion == CoachSuggestionStatus.Pending && today > review.TargetWeek.AddDays(6) ? "Expired" : review.Suggestion.ToString());
}

/// <summary>The runner's answer to the coach's suggestion for a reviewed week. Accepting makes the change; declining keeps the plan.</summary>
public sealed record AnswerPersonalCoachSuggestionCommand(DateOnly WeekStart, bool Accept) : IRequest<PersonalCoachDto>;

internal sealed class AnswerPersonalCoachSuggestionHandler(IApplicationDbContext db, CurrentRunner current, IPersonalCoachSettings settings,
    PlanBuilder builder, TimeProvider time) : IRequestHandler<AnswerPersonalCoachSuggestionCommand, PersonalCoachDto>
{
    public async Task<PersonalCoachDto> Handle(AnswerPersonalCoachSuggestionCommand request, CancellationToken cancellationToken)
    {
        var runner = await current.RequireAsync(cancellationToken);
        if (!settings.Enabled || settings.RunnerId != runner.Id || !runner.PrivatePrescriptionsEnabled)
            throw new NotFoundException("Personal coach", "me");
        var saved = await db.SavedPlans.SingleOrDefaultAsync(p => p.RunnerId == runner.Id && p.Status == SavedPlanStatus.Active, cancellationToken);
        var week = saved?.Prescription is null ? null : await db.PersonalCoachWeeks.SingleOrDefaultAsync(w => w.RunnerId == runner.Id
            && w.WeekStart == request.WeekStart && w.SavedPlanId == saved.Id && w.Status == PersonalCoachWeekStatus.Done, cancellationToken);
        if (saved?.Prescription is not { } prescription || week?.Review is not { } review)
            throw new NotFoundException("Coach suggestion", request.WeekStart.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        if (review.Suggestion != CoachSuggestionStatus.Pending)
            throw new ConflictException("suggestion_answered", "This suggestion has already been answered.");
        var today = CoachCalls.LocalToday(runner, time);
        if (today > review.TargetWeek.AddDays(6))
            throw new ConflictException("suggestion_expired", "This suggestion was for a week that has finished.");

        var now = time.GetUtcNow();
        if (request.Accept)
        {
            if (review.Change is { Kind: CoachChangeKind.Paces, PaceShiftSeconds: > 0 })
            {
                if (await GetPersonalCoachHandler.FeedbackBlocksProgressionAsync(db, saved, review.WeekStart, today, cancellationToken))
                    throw new ConflictException("suggestion_feedback_changed", GetPersonalCoachHandler.FeedbackChangedMessage);
            }
            var revised = PrescriptionRevision.Apply(prescription, review.Change, today, PersonalCoachRunner.ProtectedDates(saved));
            var baseline = builder.BuildPlan(SavedPlanMapping.ToQuery(saved));
            revised.Validate(baseline, baseline.StartDate);
            var touched = prescription.Sessions.Where(s => !revised.Sessions.Contains(s)).ToList();
            saved.ReviseByCoach(revised, new PrescriptionChange(review.WeekStart, now, review.Change.Kind, review.Change.Summary, touched, prescription.Paces), today);
        }

        week.Answer(request.Accept, now);
        await db.SaveChangesAsync(cancellationToken);
        return await GetPersonalCoachHandler.LoadAsync(db, runner, time, cancellationToken);
    }
}
