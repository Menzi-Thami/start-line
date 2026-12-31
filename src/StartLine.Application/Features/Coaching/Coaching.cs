using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StartLine.Application.Common;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.Account;
using StartLine.Application.Features.CheckIns;
using StartLine.Application.Features.MyPlans;
using StartLine.Application.Features.Plans;
using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;
using StartLine.Domain.Runners;

namespace StartLine.Application.Features.Coaching;

/// <summary>
/// The coach's call for one week, as the client shows it. Reasons are codes; the client words them. <c>Fitness</c> is the
/// race time recorded runs pointed to that week, <c>PaceFactor</c> the nudge to the paces without them (1 is none).
/// </summary>
public sealed record CoachNoteDto(
    DateOnly WeekStart,
    CoachVerdict Verdict,
    bool HoldVolume,
    int DoseStep,
    bool CutbackNow,
    IReadOnlyList<CoachReason> Reasons,
    TimeSpan? Fitness = null,
    double PaceFactor = 1,
    double? WeeklyKm = null,
    LongRunFormat? LongRun = null,
    EnduranceStatus? Durability = null)
{
    public static CoachNoteDto From(CoachDecision d)
    {
        ArgumentNullException.ThrowIfNull(d);
        return new(d.WeekStart, d.Verdict, d.HoldVolume, d.DoseStep, d.CutbackNow, d.Reasons, d.Fitness, d.PaceFactor, d.WeeklyKm, d.LongRun, d.Durability);
    }
}

/// <summary>The coach's calls on a saved plan, oldest first. Every reader of a saved plan builds it with these.</summary>
internal static class CoachCalls
{
    public static async Task<IReadOnlyList<CoachDecision>> ForAsync(IApplicationDbContext db, Guid planId, CancellationToken cancellationToken)
    {
        var weeks = await db.CoachWeeks.AsNoTracking()
            .Where(w => w.SavedPlanId == planId)
            .OrderBy(w => w.WeekStart)
            .ToListAsync(cancellationToken);
        IReadOnlyList<CoachDecision> calls = [.. weeks.Select(w => w.ToDecision())];
        // Only a call that found last week short can turn out to have been a break.
        return calls.Any(c => c.Reasons.Contains(CoachReason.MissedVolume))
            ? TrainingBreaks.Forgive(calls, await db.SavedPlans.AsNoTracking().Where(p => p.Id == planId).Select(p => p.Breaks).SingleOrDefaultAsync(cancellationToken))
            : calls;
    }

    /// <summary>Today where the runner is: a week starts on their Monday, not UTC's.</summary>
    public static DateOnly LocalToday(Runner runner, TimeProvider time) =>
        DateOnly.FromDateTime(time.LocalNow(TimeProviderExtensions.ZoneOf(runner.TimeZone)));
}

/// <summary>
/// Opens the runner's saved plan with already accepted coaching calls. Reading a plan never accepts a new call;
/// review and apply endpoints make proposed weekly changes explicit.
/// </summary>
public sealed record CoachMyPlanCommand(Guid Id) : IRequest<SavedPlanDto>;

internal sealed class CoachMyPlanHandler(IApplicationDbContext db, CurrentRunner current, PlanBuilder builder, PlanCoach coach, TimeProvider time, TrainingLifecycle lifecycle)
    : IRequestHandler<CoachMyPlanCommand, SavedPlanDto>
{
    public async Task<SavedPlanDto> Handle(CoachMyPlanCommand request, CancellationToken cancellationToken)
    {
        var runner = await current.FindAsync(cancellationToken);
        if (runner is not null) await lifecycle.ConcludeAsync(runner, cancellationToken);
        var saved = runner is null
            ? null
            : await db.SavedPlans.AsNoTracking().SingleOrDefaultAsync(p => p.Id == request.Id && p.RunnerId == runner.Id, cancellationToken);
        if (runner is null || saved is null)
        {
            throw new NotFoundException("Saved plan", request.Id.ToString());
        }

        var query = SavedPlanMapping.ToQuery(saved);
        var calls = await coach.CallsAsync(saved, runner, cancellationToken);
        return new SavedPlanDto(saved.Id, saved.Name, saved.CreatedAt, query, builder.Build(saved, calls, saved.Adjustments, CoachCalls.LocalToday(runner, time)), saved.Status,
            [.. calls.Select(CoachNoteDto.From)], PlanAnswers.StampOf(saved));
    }
}

/// <summary>
/// Reads accepted calls, previews the current week's proposal without saving, and persists a call only after explicit
/// application. Reminders and plan readers use the same accepted calls.
/// </summary>
internal sealed class PlanCoach(IApplicationDbContext db, PlanBuilder builder, TimeProvider time)
{
    public async Task<IReadOnlyList<CoachDecision>> CallsAsync(SavedPlan saved, Runner runner, CancellationToken cancellationToken, bool preview = false, RecoveryReadiness recovery = RecoveryReadiness.NotReported)
    {
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(runner);
        var calls = await CoachCalls.ForAsync(db, saved.Id, cancellationToken);
        if (!preview || saved.Prescription is not null || saved.Status != SavedPlanStatus.Active)
        {
            return calls;
        }

        var plan = builder.BuildPlan(saved, calls, saved.Adjustments, CoachCalls.LocalToday(runner, time));
        var call = await DecideThisWeekAsync(saved, runner, plan, calls, recovery, cancellationToken);
        return call is null ? calls : [.. calls, call];
    }

    public async Task AcceptAsync(Guid planId, CoachDecision call, bool changedPlan, RecoveryReadiness recovery, CancellationToken cancellationToken)
    {
        db.CoachWeeks.Add(CoachWeek.From(planId, call));
        db.CoachingDecisions.Add(CoachingDecisionLog.Record(planId, call, CoachingOutcome.Accepted, changedPlan, recovery, time.GetUtcNow()));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("coaching_changed", "Your plan changed on another device. Review it again.");
        }
        catch (DbUpdateException)
        {
            if (await db.CoachWeeks.AsNoTracking().AnyAsync(w => w.SavedPlanId == planId && w.WeekStart == call.WeekStart, cancellationToken))
            {
                throw new ConflictException("coaching_changed", "Your coaching changed on another device. Review the latest suggestion before applying it.");
            }

            throw;
        }
    }

    private async Task<CoachDecision?> DecideThisWeekAsync(
        SavedPlan saved, Runner runner, TrainingPlan plan, IReadOnlyList<CoachDecision> calls, RecoveryReadiness recovery, CancellationToken cancellationToken)
    {
        var today = CoachCalls.LocalToday(runner, time);
        var targetDay = today.DayOfWeek == DayOfWeek.Sunday ? today.AddDays(1) : today;
        var week = plan.Weeks.FirstOrDefault(w => w.StartDate <= targetDay && targetDay < w.StartDate.AddDays(7));
        var lastWeek = week is null ? null : plan.Weeks.FirstOrDefault(w => w.StartDate == week.StartDate.AddDays(-7));
        if (week is null || lastWeek is null || week.Phase == TrainingPhase.RaceWeek || calls.Any(c => c.WeekStart == week.StartDate)
            // A planned break isn't reviewed while it lasts.
            || plan.IsAway(today)
            // The runner made the plan easier or harder this week, and the rest of the week stays as it was. The next review is Monday's.
            || saved.Past?.Until >= week.StartDate.AddDays(7))
        {
            return null;
        }

        var from = lastWeek.StartDate;
        var to = week.StartDate;
        var checkIns = await db.SessionCheckIns.AsNoTracking()
            .Where(c => c.SavedPlanId == saved.Id && c.Date >= from && c.Date < to)
            .ToListAsync(cancellationToken);
        // Uploads only: the call is kept for good, and a synced Strava run may stay seven days at most, along with anything
        // worked out from it. A runner who ran it ticks the session, and that check-in is theirs to keep.
        var runs = await db.Activities.AsNoTracking()
            .Where(a => a.RunnerId == runner.Id && a.Source == ActivitySource.Upload && a.LocalDate >= from && a.LocalDate < to)
            .ToListAsync(cancellationToken);

        var evidence = CoachEvidence.ForWeek(lastWeek.Sessions, checkIns, runs);
        // One time trial is a test the coach may have asked for, not extra load on top of the week.
        var trial = checkIns.FirstOrDefault(CoachEvidence.IsTimeTrial);
        var additional = checkIns.Any(c => c.IsAdditional && c.Status != CheckInStatus.Skipped && c != trial);
        var hurt = checkIns.Any(c => c.Pain == PainLevel.ChangedRunning);

        // A replan last week or this week has just rebuilt the plan from where the runner is: judging the week behind it
        // again would count the same setback twice.
        // Nor is a week the runner took off: being away is a plan, not a sign of anything.
        var wasAway = plan.Breaks?.Any(b => b.From < week.StartDate && b.Back > lastWeek.StartDate) == true;
        if (wasAway || saved.Inputs.Replan is { } replan && replan.From >= lastWeek.StartDate)
        {
            // Paces carry on as they were: the replan already starts from where the runner is.
            var previous = calls.LastOrDefault(c => c.WeekStart < week.StartDate);
            var asPlanned = CoachDecision.AsPlanned(week.StartDate, CoachVerdict.OnTrack, wasAway ? CoachReason.BackFromABreak : CoachReason.JustReplanned);
            return WeeklyReview.Guide(asPlanned with { Fitness = previous?.Fitness, PaceFactor = previous?.FactorAgainst(plan.GoalTime) ?? 1, Goal = plan.GoalTime }, evidence, calls, new(week, lastWeek, recovery, plan.GoalTime, additional, hurt));
        }

        var history = await HistoryAsync(saved, runner, plan, week.StartDate, cancellationToken);
        if (trial is not null)
        {
            var ahead = Fitness.FromReported(plan.RaceDistance, plan.GoalTime, week.StartDate, CoachEvidence.ReportedEfforts([trial])) is not null;
            evidence = CoachEvidence.WithTimeTrial(evidence, trial, ahead);
        }

        var call = WeeklyCoach.Decide(week.StartDate, evidence, calls.FirstOrDefault(c => c.WeekStart == lastWeek.StartDate));
        call = WithFitness(call, plan, evidence, calls, history) with { Goal = plan.GoalTime };
        var durability = Durability.Read(plan.RaceDistance, history.LongRuns).Status;
        var facts = new WeeklyReviewFacts(week, lastWeek, recovery, plan.GoalTime, additional, hurt, new ProgressFacts(plan.Category, plan.RaceDate,
            TrainingPlanGenerator.MostWeekKm(builder.ParametersOf(SavedPlanMapping.ToQuery(saved))), durability,
            history.RanKm(lastWeek), history.RanKm(plan.Weeks.FirstOrDefault(w => w.StartDate == lastWeek.StartDate.AddDays(-7))), saved.Inputs.Experience,
            LongRunChoice.IsSizedToTheRunner(plan.Weeks.FirstOrDefault(w => w.StartDate == week.StartDate.AddDays(7))?.Sessions.FirstOrDefault(s => WeeklyAssessments.IsLong(s.Type)))));
        var guided = WeeklyReview.Guide(call, evidence, calls, facts) with { Durability = durability };

        return WithoutEmptySteps(guided, call.DoseStep, week, lastWeek,
            tried => builder.BuildPlan(saved, [.. calls, tried], saved.Adjustments, today).Weeks.First(w => w.StartDate == week.StartDate));
    }

    /// <summary>A step up the plan has no room for changes nothing, so it's never offered as one.</summary>
    /// <param name="doseStep">What the hard session would have done, had the distance not come first.</param>
    /// <param name="week">The week as the plan has it now.</param>
    /// <param name="built">The week as a call would have it.</param>
    internal static CoachDecision WithoutEmptySteps(CoachDecision guided, int doseStep, PlanWeek week, PlanWeek lastWeek, Func<CoachDecision, PlanWeek> built)
    {
        ArgumentNullException.ThrowIfNull(guided);
        // Easy runs have a longest length, so a plan can have no room for more distance. The hard session steps up instead.
        if (guided is { WeeklyKm: { } km, HoldVolume: false } && built(guided).PlannedKm < Math.Min(km, week.PlannedKm + WeeklyMileage.SmallestStepKm) - 0.5)
        {
            guided = guided with { WeeklyKm = null, DoseStep = Math.Max(0, doseStep) };
        }

        // A hard session has one too. Then nothing asks for more this week, unless the week was growing anyway.
        if (guided.DoseStep > 0 && HardSessions(guided) == HardSessions(guided with { DoseStep = 0 }))
        {
            guided = guided with { DoseStep = 0 };
            if (week.PlannedKm <= lastWeek.PlannedKm + 0.1) guided = guided with { Reasons = [.. guided.Reasons.Where(r => r != CoachReason.OneDemandAtATime)] };
        }

        return guided;

        string HardSessions(CoachDecision tried) => string.Join('|', built(tried).Sessions.Where(s => ExpectedEffort.IsHard(s.Type)).Select(s => $"{s.Date} {s.Type} {s.DistanceKm} {s.Detail}"));
    }

    /// <summary>
    /// The weeks behind the call, from what may be kept for good: check-ins and uploads. A Strava run is never read here.
    /// </summary>
    private sealed record History(IReadOnlyList<PlanWeek> Weeks, IReadOnlyList<SessionCheckIn> CheckIns, IReadOnlyList<Activity> Uploads)
    {
        public IReadOnlyList<RunEvidence> LongRuns => CoachEvidence.ForWeek(Weeks.SelectMany(w => w.Sessions), CheckIns, Uploads);

        public double? RanKm(PlanWeek? week)
        {
            if (week is null) return null;
            var end = week.StartDate.AddDays(7);
            var extra = CheckIns.Where(c => c.IsAdditional && c.Status != CheckInStatus.Skipped && c.Date >= week.StartDate && c.Date < end).Select(c => c.DistanceKm);
            return WeeklyMileage.RanKm(CoachEvidence.ForWeek(week.Sessions, CheckIns, Uploads), extra);
        }
    }

    /// <summary>
    /// Whether the changed plan's first race-pace long run is within reach of what the runner finished in the last six weeks,
    /// even if it's weeks away. If not, they keep the plan they have and can ask again once they've done more.
    /// </summary>
    public async Task<bool> CanEnterAsync(
        SavedPlan saved, Runner runner, IReadOnlyList<CoachDecision> calls, TrainingPlanDto candidate, DateOnly from, CancellationToken cancellationToken)
    {
        var work = NextRacePaceKm(candidate, from);
        return LongRunChoice.CanEnterBlocks(work, 0)
            || LongRunChoice.CanEnterBlocks(work, await FinishedRacePaceKmAsync(saved, runner, calls, from, cancellationToken));
    }

    /// <summary>The goal-pace running in a marathon plan's next long run that has any. 0 when there is none, or it's another race.</summary>
    public static double NextRacePaceKm(TrainingPlanDto plan, DateOnly from)
    {
        ArgumentNullException.ThrowIfNull(plan);
        static double Work(SessionStepDto step) => step.Steps.Count > 0
            ? step.Times * step.Steps.Sum(Work)
            : step.Zone == Domain.Running.PaceZone.Race ? step.DistanceKm ?? 0 : 0;
        return plan.Category != DistanceCategory.Marathon ? 0 : plan.Weeks.SelectMany(w => w.Sessions)
            .Where(s => s.Date >= from && s.Type == SessionType.LongRunRacePace)
            .OrderBy(s => s.Date).FirstOrDefault()?.Steps.Sum(Work) ?? 0;
    }

    /// <summary>The most goal-pace running in a long run the runner finished well in the last weeks: what an update can build on.</summary>
    private async Task<double> FinishedRacePaceKmAsync(SavedPlan saved, Runner runner, IReadOnlyList<CoachDecision> calls, DateOnly before, CancellationToken cancellationToken)
    {
        var history = await HistoryAsync(saved, runner, builder.BuildPlan(saved, calls, saved.Adjustments, before), before, cancellationToken);
        var since = before.AddDays(-7 * Durability.WindowWeeks);
        return LongRunChoice.FinishedRacePaceKm(history.LongRuns.Where(e => e.Session.Date >= since));
    }

    private async Task<History> HistoryAsync(SavedPlan saved, Runner runner, TrainingPlan plan, DateOnly before, CancellationToken cancellationToken)
    {
        var since = before.AddDays(-7 * Math.Max(Durability.WindowWeeks, Fitness.WindowDays / 7));
        return new(
            [.. plan.Weeks.Where(w => w.StartDate >= since && w.StartDate < before)],
            await db.SessionCheckIns.AsNoTracking().Where(c => c.SavedPlanId == saved.Id && c.Date >= since && c.Date < before).ToListAsync(cancellationToken),
            await db.Activities.AsNoTracking()
                .Where(a => a.RunnerId == runner.Id && a.Source == ActivitySource.Upload && a.LocalDate >= since && a.LocalDate < before)
                .ToListAsync(cancellationToken));
    }

    /// <summary>
    /// What the runner could race this week, from the best efforts in their recent uploaded runs. Without any, how last
    /// week's hard sessions felt nudges the paces instead. Kept with the call, so never worked out from a Strava run: those
    /// stay seven days at most, and so must anything derived from them.
    /// </summary>
    private static CoachDecision WithFitness(CoachDecision call, TrainingPlan plan, IReadOnlyList<RunEvidence> lastWeek, IReadOnlyList<CoachDecision> calls, History history)
    {
        var recorded = Fitness.Estimate(plan.RaceDistance, call.WeekStart, CoachEvidence.Efforts(history.Uploads));
        // A run they timed themselves counts too, but only as proof they're quicker than the goal, never slower.
        var reported = Fitness.FromReported(plan.RaceDistance, plan.GoalTime, call.WeekStart, CoachEvidence.ReportedEfforts(history.CheckIns));
        var fitness = recorded is null || reported < recorded ? reported ?? recorded : recorded;
        var previousFactor = calls.LastOrDefault(c => c.WeekStart < call.WeekStart)?.FactorAgainst(plan.GoalTime) ?? 1;
        return call with
        {
            Fitness = fitness,
            PaceFactor = fitness is null ? Fitness.PaceFactor(previousFactor, lastWeek) : 1,
        };
    }
}

/// <summary>
/// A read-only preview and a fingerprint of exactly the plan the runner reviewed. With that fingerprint the runner accepts
/// the suggestion, or declines it: a decline changes nothing but is kept in their coaching history.
/// </summary>
public sealed record WeeklyReviewDto(DateOnly ReviewedWeek, DateOnly TargetWeek, int RunsPlanned, int RunsCompleted, int Skipped,
    int MissingCheckIns, int Substitutions, double PlannedKm, double ReportedKm, int UnknownDistances, RecoveryReadiness Recovery,
    bool RecoveryFromCheckIn = false, EnduranceStatus? Durability = null);
public sealed record CoachingProposalDto(string Token, bool HasChanges, bool CanApply, SavedPlanDto Proposed, WeeklyReviewDto? Review = null, string? UnsupportedReason = null, bool AiTips = false, bool Declined = false, int? UpgradeFrom = null);

public sealed record ReviewCoachingCommand(Guid Id, string? AcceptToken = null, RecoveryReadiness Recovery = RecoveryReadiness.NotReported, bool Decline = false, bool IncludeUpgrade = false) : IRequest<CoachingProposalDto>;

internal sealed class ReviewCoachingHandler(IApplicationDbContext db, CurrentRunner current, PlanBuilder builder, PlanCoach coach, TimeProvider time, ICoachFocus focus)
    : IRequestHandler<ReviewCoachingCommand, CoachingProposalDto>
{
    public async Task<CoachingProposalDto> Handle(ReviewCoachingCommand request, CancellationToken cancellationToken)
    {
        var saved = await OwnPlan.FindAsync(db, current, request.Id, cancellationToken);
        var runner = await current.FindAsync(cancellationToken) ?? throw new NotFoundException("Runner", "me");
        var existing = await CoachCalls.ForAsync(db, saved.Id, cancellationToken);
        if (!Enum.IsDefined(request.Recovery)) throw new Domain.Common.DomainException("Choose how recovered you feel.");
        var today = CoachCalls.LocalToday(runner, time);
        // Not answered here: today's or yesterday's check-in answers instead, and the review says so. The runner still applies it.
        var fromCheckIn = request.Recovery == RecoveryReadiness.NotReported ? await ReadinessForReview.LatestAsync(db, runner.Id, today, cancellationToken) : null;
        var recovery = fromCheckIn ?? request.Recovery;
        var proposed = await coach.CallsAsync(saved, runner, cancellationToken, preview: true, recovery: recovery);
        var query = SavedPlanMapping.ToQuery(saved);
        var targetDay = today.DayOfWeek == DayOfWeek.Sunday ? today.AddDays(1) : today;
        var targetWeek = targetDay.AddDays(-((int)targetDay.DayOfWeek + 6) % 7);
        var plan = builder.Build(saved, proposed, saved.Adjustments, targetWeek);
        var original = builder.Build(saved, existing, saved.Adjustments, targetWeek);
        var from = targetWeek.AddDays(-7);
        var answers = await db.SessionCheckIns.AsNoTracking().Where(c => c.SavedPlanId == saved.Id && c.Date >= from && c.Date < targetWeek).OrderBy(c => c.Id).ToListAsync(cancellationToken);
        var uploads = await db.Activities.AsNoTracking().Where(a => a.RunnerId == runner.Id && a.Source == ActivitySource.Upload && a.LocalDate >= from && a.LocalDate < targetWeek).OrderBy(a => a.Id).ToListAsync(cancellationToken);
        WeeklyReviewDto? review = null;
        if (original.Weeks.FirstOrDefault(w => w.StartDate == from) is { } reviewed)
        {
            var sessions = reviewed.Sessions.Where(s => SessionCheckIn.IsCheckable(s.Type)).ToList();
            var logged = sessions.Select(s => new { Entry = answers.FirstOrDefault(c => !c.IsAdditional && c.Date == s.Date && c.SessionType == s.Type), Uploaded = uploads.Any(a => a.LocalDate == s.Date && a.PlannedSession?.SessionType == s.Type) }).ToList();
            var km = uploads.Sum(a => a.DistanceKm) + answers.Where(c => c.Status != CheckInStatus.Skipped && c.DistanceKm.HasValue && !uploads.Any(a => a.Id == c.ActivityId || !c.IsAdditional && a.LocalDate == c.Date)).Sum(c => c.DistanceKm!.Value);
            review = new(from, targetWeek, sessions.Count, logged.Count(c => c.Entry is { Status: not CheckInStatus.Skipped } || c.Entry is null && c.Uploaded),
                logged.Count(c => c.Entry?.Status == CheckInStatus.Skipped), logged.Count(c => c.Entry is null && !c.Uploaded),
                logged.Count(c => c.Entry is { } e && (e.Status == CheckInStatus.SwappedForEasy || e.ActualSessionType is { } actual && actual != e.SessionType)),
                reviewed.PlannedKm, km, answers.Count(c => c.Status != CheckInStatus.Skipped && c.DistanceKm is null && !uploads.Any(a => a.Id == c.ActivityId || !c.IsAdditional && a.LocalDate == c.Date)), recovery, fromCheckIn is not null);
        }
        if (review is not null && Durability.Matters(plan.Category))
        {
            review = review with { Durability = proposed.LastOrDefault(c => c.WeekStart == targetWeek)?.Durability };
        }

        var completedToday = await db.SessionCheckIns.AnyAsync(c => c.SavedPlanId == saved.Id && c.Date == today && !c.IsAdditional && c.Status != CheckInStatus.Skipped, cancellationToken);
        var originalPast = original.Weeks.SelectMany(w => w.Sessions).Where(s => s.Date < today || completedToday && s.Date == today);
        var proposedPast = plan.Weeks.SelectMany(w => w.Sessions).Where(s => s.Date < today || completedToday && s.Date == today);
        if (JsonSerializer.Serialize(originalPast) != JsonSerializer.Serialize(proposedPast))
        {
            // Weekly calls fit a whole week. Never rewrite sessions whose days have passed or were already completed;
            // the existing replan flow can rebuild from next Monday without touching this week's history.
            proposed = existing;
            plan = original;
        }

        var pending = proposed.LastOrDefault(c => !existing.Any(e => e.WeekStart == c.WeekStart));
        var canApply = pending is not null && !(today.DayOfWeek == DayOfWeek.Sunday && review?.MissingCheckIns > 0);
        int? upgradeFrom = null;
        if (request.IncludeUpgrade && canApply && saved.Status == SavedPlanStatus.Active && saved.Prescription is null
            // Version 5 plans have a level, and only the runner chooses that (LevelReview).
            && saved.Inputs.GeneratorVersion < TrainingPlanGenerator.RacePaceLongRunsVersion && targetWeek >= today
            && review is { Recovery: RecoveryReadiness.Ready, RunsPlanned: > 0, MissingCheckIns: 0, Skipped: 0, Substitutions: 0 }
            && pending is { Verdict: CoachVerdict.OnTrack or CoachVerdict.Thriving, HoldVolume: false, CutbackNow: false, DoseStep: 0 }
            && pending.Durability != EnduranceStatus.Fading
            && !answers.Any(c => c.IsAdditional || c.Pain is PainLevel.Niggle or PainLevel.ChangedRunning)
            && !(saved.Inputs.Replan is { } recent && recent.From >= from)
            && !saved.Breaks.Any(b => b.Back >= from)
            && !saved.Adjustments.Any(a => a.Date >= targetWeek || a.MovedFrom >= targetWeek)
            && !await db.SessionCheckIns.AnyAsync(c => c.SavedPlanId == saved.Id && c.Date >= targetWeek, cancellationToken)
            && !await db.Activities.AnyAsync(a => a.RunnerId == runner.Id && a.LocalDate >= targetWeek, cancellationToken))
        {
            var latest = query with { Version = TrainingPlanGenerator.RacePaceLongRunsVersion };
            var past = await PlanHistory.PastAsync(db, builder, saved, existing, targetWeek, cancellationToken);
            try
            {
                var call = LongRunChoice.ForUpdatedPlan(pending, plan.Category);
                IReadOnlyList<CoachDecision> calls = [.. proposed.Where(c => c != pending), call];
                var candidate = builder.Build(latest, calls, saved.Adjustments, targetWeek, past, saved.Breaks, saved.RanElsewhere);
                if (FitsWeek(plan, candidate, review) && ChangesTraining(plan, candidate, targetWeek)
                    && await coach.CanEnterAsync(saved, runner, existing, candidate, targetWeek, cancellationToken))
                {
                    (pending, proposed) = (call, calls);
                    upgradeFrom = saved.Inputs.GeneratorVersion;
                    plan = candidate;
                    query = latest;
                }
            }
            catch (Exception error) when (error is Domain.Common.DomainException or FluentValidation.ValidationException)
            {
                // Older inputs can still use their normal weekly review.
            }
        }

        var dto = new SavedPlanDto(saved.Id, saved.Name, saved.CreatedAt, query, plan, saved.Status, [.. proposed.Select(CoachNoteDto.From)], PlanAnswers.StampOf(saved));
        var token = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { dto, upgradeFrom, today, saved.Version, review, answers = answers.Select(c => new { c.Id, c.Date, c.SessionType, c.IsAdditional, c.Answers }), uploads = uploads.Select(a => new { a.Id, a.LocalDate, a.DistanceKm, a.MovingTime }) }))));
        var changed = JsonSerializer.Serialize(original) != JsonSerializer.Serialize(plan);
        if (request.AcceptToken is not null)
        {
            if (request.AcceptToken != token || !canApply || pending is null || saved.Status != SavedPlanStatus.Active)
            {
                throw new ConflictException("coaching_changed", "Your running or plan has changed. Review the latest suggestion before applying it.");
            }

            if (request.Decline)
            {
                db.CoachingDecisions.Add(CoachingDecisionLog.Record(saved.Id, pending, CoachingOutcome.Declined, changed, recovery, time.GetUtcNow()));
                await db.SaveChangesAsync(cancellationToken);
                // Nothing changes: the plan stays as the runner had it, and the suggestion can be reviewed again.
                dto = dto with { Inputs = SavedPlanMapping.ToQuery(saved), Plan = original, Coaching = [.. existing.Select(CoachNoteDto.From)] };
                return new(token, false, canApply, dto, review);
            }

            if (upgradeFrom.HasValue)
            {
                db.SavedPlans.Attach(saved);
                await PlanHistory.RememberAsync(db, builder, saved, existing, targetWeek, cancellationToken);
                saved.Update(saved.Inputs with { GeneratorVersion = TrainingPlanGenerator.RacePaceLongRunsVersion });
            }
            await coach.AcceptAsync(saved.Id, pending, changed, recovery, cancellationToken);
            // The apply response is the current view, while the preview shows the target week’s zones.
            dto = dto with { Answers = PlanAnswers.StampOf(saved), Plan = builder.Build(saved, proposed, saved.Adjustments, today) };
        }

        var declined = pending is not null && await DeclinedWeeks.HasAsync(db, saved.Id, pending, cancellationToken);
        return new(token, changed, canApply, dto, review, saved.Prescription is null ? null :
            "Weekly regeneration is unavailable for private prescriptions. Rate your runs and preview Ease the rest of this week for a safe reduction, or import a reviewed replacement.", AiTips: focus.UsesProvider, Declined: declined, UpgradeFrom: upgradeFrom);
    }

    /// <summary>Whether the newer engine asks for anything different from here on. For some races it doesn't, so there's nothing to offer.</summary>
    private static bool ChangesTraining(TrainingPlanDto current, TrainingPlanDto next, DateOnly from)
    {
        static string Ahead(TrainingPlanDto plan, DateOnly from) => JsonSerializer.Serialize(plan.Weeks.Where(w => w.StartDate >= from));
        return Ahead(current, from) != Ahead(next, from);
    }

    private static bool FitsWeek(TrainingPlanDto current, TrainingPlanDto next, WeeklyReviewDto review)
    {
        if (current.Race != next.Race || current.GoalTime != next.GoalTime || current.StartDate != next.StartDate
            || !current.Weeks.Select(w => w.StartDate).SequenceEqual(next.Weeks.Select(w => w.StartDate))) return false;

        var before = current.Weeks.First(w => w.StartDate == review.TargetWeek);
        var after = next.Weeks.First(w => w.StartDate == review.TargetWeek);
        var baseline = review.UnknownDistances == 0 ? review.ReportedKm : review.PlannedKm;
        return !before.IsCutback && !after.IsCutback && before.Phase == after.Phase
            && after.Phase is not (TrainingPhase.Taper or TrainingPhase.RaceWeek)
            && after.PlannedKm <= Math.Max(before.PlannedKm, baseline * 1.10) + 0.001;
    }
}

/// <summary>A week's suggestion the runner said no to, on any device. It comes back only if the coach now reads the week differently.</summary>
internal static class DeclinedWeeks
{
    public static async Task<bool> HasAsync(IApplicationDbContext db, Guid planId, CoachDecision call, CancellationToken cancellationToken) =>
        await db.CoachingDecisions.AsNoTracking().Where(d => d.SavedPlanId == planId && d.WeekStart == call.WeekStart)
            .OrderByDescending(d => d.DecidedAt).FirstOrDefaultAsync(cancellationToken) is { Outcome: CoachingOutcome.Declined } last && last.Verdict == call.Verdict;
}
