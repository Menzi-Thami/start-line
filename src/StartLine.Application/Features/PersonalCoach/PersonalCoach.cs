using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StartLine.Application.Common;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.Account;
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
/// Every Monday morning (the runner's own time), reviews the week just gone against their current private plan, makes at
/// most one small change to it in place, keeps the review for Home and sends a push saying it's ready (nothing about the
/// plan travels in the push). Claimed per runner and week, so it happens once however many instances run it.
/// </summary>
internal sealed partial class PersonalCoachRunner(
    IApplicationDbContext db,
    IPersonalCoachSettings settings,
    Features.PrivateCoachPilot.IPrivateCoachPilotSettings pilotSettings,
    Features.PrivateCoachPilot.IPrivateCoachPilotAutoReview pilotReview,
    IPersonalTrainingData data,
    PlanBuilder builder,
    NotificationDeliverer deliverer,
    ILogger<PersonalCoachRunner> logger) : IPersonalCoach
{
    /// <summary>The review runs from 06:00 until noon on the runner's Monday, so a sleeping app still catches it.</summary>
    public const int FirstHour = 6;
    public const int LastHour = 11;
    public const int DefaultMaxHeartRate = 190;

    /// <summary>The Monday of the week to review, or null outside Monday morning.</summary>
    public static DateOnly? WeekDue(Runner runner, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(runner);
        var local = TimeZoneInfo.ConvertTime(now, TimeProviderExtensions.ZoneOf(runner.TimeZone));
        return local.DayOfWeek == DayOfWeek.Monday && local.Hour is >= FirstHour and <= LastHour
            ? DateOnly.FromDateTime(local.Date).AddDays(-7) : null;
    }

    public async Task<bool> RunDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!settings.Enabled || settings.RunnerId is not { } runnerId) return false;
        var runner = await db.Runners.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runnerId, cancellationToken);
        if (runner is not { PrivatePrescriptionsEnabled: true } || WeekDue(runner, now) is not { } week) return false;
        var saved = await db.SavedPlans.SingleOrDefaultAsync(p => p.RunnerId == runnerId && p.Status == SavedPlanStatus.Active, cancellationToken);
        if (saved?.Prescription is null) return false;
        if (await ClaimAsync(runnerId, week, now, cancellationToken) is not { } claim)
        {
            // A previous pass may have saved the review but stopped before queuing its push.
            var completed = await db.PersonalCoachWeeks.AsNoTracking()
                .Where(w => w.RunnerId == runnerId && w.WeekStart == week && w.Status == PersonalCoachWeekStatus.Done)
                .Select(w => new { w.SavedPlanId, w.CompletedAt }).SingleOrDefaultAsync(cancellationToken);
            if (completed?.SavedPlanId is { } planId && planId == saved.Id && completed.CompletedAt is { } completedAt)
            {
                await TryNotifyAsync(runnerId, planId, week, completedAt, cancellationToken);
                await TryPilotReviewAsync(runnerId, week, now, cancellationToken);
            }
            return false;
        }

        try
        {
            var today = week.AddDays(7);
            var read = await data.ReadAsync(week.AddDays(-28), week.AddDays(6), cancellationToken);
            var previous = await db.PersonalCoachWeeks.AsNoTracking()
                .Where(w => w.RunnerId == runnerId && w.WeekStart == week.AddDays(-7) && w.Status == PersonalCoachWeekStatus.Done)
                .Select(w => w.Review).SingleOrDefaultAsync(cancellationToken);
            var protectedDates = saved.Adjustments.Select(a => a.Date)
                .Concat(saved.Adjustments.Where(a => a.MovedFrom is not null).Select(a => a.MovedFrom!.Value)).ToHashSet();
            var limits = PersonalCoachLimits.FromMaxHeartRate(runner.MaxHeartRate ?? settings.MaxHeartRate ?? DefaultMaxHeartRate);
            var review = Domain.Coaching.PersonalCoach.Review(new PersonalWeekInput(week, today, saved.Prescription.Sessions.Single(s => s.Type == SessionType.Race).Date, saved.Prescription,
                read.Runs, read.Recovery, limits, protectedDates, previous));

            // The opt-in pilot has one writer and its own consent/audit bounds. This older worker supplies a review only.
            if (pilotSettings.Enabled && pilotSettings.RunnerId == runnerId)
                review = review with { Change = CoachChange.None, TimeTrial = null };
            if (review.Change.Kind != CoachChangeKind.None)
            {
                try
                {
                    var revised = PrescriptionRevision.Apply(saved.Prescription, review.Change, today, protectedDates);
                    var baseline = builder.BuildPlan(SavedPlanMapping.ToQuery(saved));
                    revised.Validate(baseline, baseline.StartDate);
                    var touched = saved.Prescription.Sessions.Where(s => !revised.Sessions.Contains(s)).ToList();
                    saved.ReviseByCoach(revised, new PrescriptionChange(week, now, review.Change.Kind, review.Change.Summary, touched, saved.Prescription.Paces), today);
                }
                catch (Domain.Common.DomainException e)
                {
                    // A change the plan's own rules refuse is not made; the review still goes out, saying nothing changed.
                    LogChangeRefused(logger, week, e.Message);
                    review = review with { Change = CoachChange.None };
                }
            }

            claim.Complete(saved.Id, review, now);
            // Save the plan and the attempt-fenced review in the same transaction.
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
        await TryPilotReviewAsync(runnerId, week, now, cancellationToken);
        return true;
    }

    private async Task TryPilotReviewAsync(Guid runnerId, DateOnly week, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!pilotSettings.Enabled || pilotSettings.RunnerId != runnerId) return;
        try
        {
            // The completed review and its notification are already handled. A failed pilot save cannot be retried
            // accidentally by a later notification save in this scoped context. The next Monday pass can retry safely.
            if (await pilotReview.RunDueAsync(now, cancellationToken)) LogPilotEased(logger, week);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogPilotFailed(logger, week, exception);
        }
    }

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

    [LoggerMessage(Level = LogLevel.Information, Message = "Personal coach reviewed the week of {Week}: {Verdict}, change {Change}.")]
    private static partial void LogReviewed(ILogger logger, DateOnly week, PersonalVerdict verdict, CoachChangeKind change);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Personal coach change for the week of {Week} refused by the plan's rules: {Reason}")]
    private static partial void LogChangeRefused(ILogger logger, DateOnly week, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Personal coach notification for the week of {Week} failed; the review is saved.")]
    private static partial void LogNotificationFailed(ILogger logger, DateOnly week, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Personal coach review for the week of {Week} failed (attempt {Attempt}).")]
    private static partial void LogFailed(ILogger logger, DateOnly week, int attempt, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Private pilot applied a bounded easing after the personal coach review for the week of {Week}.")]
    private static partial void LogPilotEased(ILogger logger, DateOnly week);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Private pilot easing after the personal coach review for the week of {Week} failed; the saved review and notification are retained.")]
    private static partial void LogPilotFailed(ILogger logger, DateOnly week, Exception exception);
}

/// <summary>The coach's latest weekly review for Home, and every change it has made to the plan.</summary>
public sealed record PersonalCoachDto(PersonalWeekReview? Latest, IReadOnlyList<PersonalCoachChangeDto> Changes);

public sealed record PersonalCoachChangeDto(DateOnly WeekStart, DateTimeOffset At, CoachChangeKind Kind, string Summary);

public sealed record GetPersonalCoachQuery : IRequest<PersonalCoachDto>;

/// <summary>Only the runner the coach is for ever sees it; for everyone else it doesn't exist (404).</summary>
internal sealed class GetPersonalCoachHandler(IApplicationDbContext db, CurrentRunner current, IPersonalCoachSettings settings)
    : IRequestHandler<GetPersonalCoachQuery, PersonalCoachDto>
{
    public async Task<PersonalCoachDto> Handle(GetPersonalCoachQuery request, CancellationToken cancellationToken)
    {
        var runner = await current.RequireAsync(cancellationToken);
        if (!settings.Enabled || settings.RunnerId != runner.Id || !runner.PrivatePrescriptionsEnabled)
            throw new NotFoundException("Personal coach", "me");
        var plan = await db.SavedPlans.AsNoTracking()
            .SingleOrDefaultAsync(p => p.RunnerId == runner.Id && p.Status == SavedPlanStatus.Active, cancellationToken);
        if (plan?.Prescription is not { } prescription) return new PersonalCoachDto(null, []);
        var latest = await db.PersonalCoachWeeks.AsNoTracking()
            .Where(w => w.RunnerId == runner.Id && w.SavedPlanId == plan.Id && w.Status == PersonalCoachWeekStatus.Done)
            .OrderByDescending(w => w.WeekStart).Select(w => w.Review).FirstOrDefaultAsync(cancellationToken);
        var changes = plan.PrescriptionChanges.Select(c => new PersonalCoachChangeDto(c.WeekStart, c.At, c.Kind, c.Summary)).Reverse().ToList();
        return new PersonalCoachDto(latest is null ? null : Domain.Coaching.PersonalCoach.ForDisplay(latest, prescription), changes);
    }
}
