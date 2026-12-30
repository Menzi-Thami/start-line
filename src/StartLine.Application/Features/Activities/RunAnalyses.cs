using Microsoft.EntityFrameworkCore;
using StartLine.Application.Common;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.Account;
using StartLine.Application.Features.Coaching;
using StartLine.Application.Features.Journey;
using StartLine.Application.Features.MyPlans;
using StartLine.Application.Features.Plans;
using StartLine.Application.Features.Races;
using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Journey;
using StartLine.Domain.Plans;
using StartLine.Domain.Runners;

namespace StartLine.Application.Features.Activities;

/// <summary>
/// The race against its plan. <paramref name="Result"/> is the runner's own answer (their saved race result): null means
/// nobody has said whether they finished, and distance alone never decides it.
/// </summary>
/// <param name="CoveredShare">How much of the race distance the recording covers.</param>
public sealed record RaceReadingDto(Guid? PlanId, DateOnly RaceDate, double PlannedKm, double CoveredShare, double? GoalSeconds, RaceResultDto? Result);

/// <summary>What the runner said about this run in their check-in.</summary>
public sealed record RunFeedbackDto(CheckInStatus Status, int? Effort, PainLevel Pain, BodyArea? PainArea, LegSoreness Soreness, bool Ill, bool Cramps, string? Note);

public enum TrainingImpactKind
{
    /// <summary>The runner accepted a change to the next week, and this run was part of the week that review read.</summary>
    Applied,

    /// <summary>No change to the plan can be linked to this run. Others may have been made for other reasons.</summary>
    NothingChanged,

    /// <summary>The plan ended with this race, so there are no weeks left to change.</summary>
    PlanFinished,
    NoPlan,
}

/// <summary>
/// Only a change the runner accepted from a review that read this run. A review weighs the whole week, so even then the run
/// is one of the things behind it, never the cause.
/// </summary>
/// <param name="Reasons">Why the review made the change, as it said at the time.</param>
/// <param name="CountsInReview">The review of this run's week is still to come and can read it: it was uploaded or ticked, on the current plan.</param>
public sealed record TrainingImpactDto(TrainingImpactKind Kind, DateOnly? WeekStart = null, IReadOnlyList<CoachReason>? Reasons = null, bool CountsInReview = false);

public sealed record RunAnalysisDto(Guid ActivityId, RunAnalysis Analysis, RaceReadingDto? Race, RunFeedbackDto? Feedback, TrainingImpactDto Impact);

/// <summary>
/// A run read against its session, the weeks before it and the runner's own answers. Worked out on every read and never
/// stored, so nothing from Strava is kept by it; the weeks before it are read from check-ins and uploads only.
/// </summary>
public sealed record GetMyRunAnalysisQuery(Guid Id) : IRequest<RunAnalysisDto>;

internal sealed class GetMyRunAnalysisHandler(IApplicationDbContext db, CurrentRunner current, PlanBuilder builder, IRaceCatalogue catalogue, TimeProvider time)
    : IRequestHandler<GetMyRunAnalysisQuery, RunAnalysisDto>
{
    public async Task<RunAnalysisDto> Handle(GetMyRunAnalysisQuery request, CancellationToken cancellationToken)
    {
        var runner = await current.FindAsync(cancellationToken);
        // Someone else's run is "not found", never "forbidden": the API must not confirm it exists.
        var run = runner is null ? null : await db.Activities.AsNoTracking().Visible(time.GetUtcNow())
            .SingleOrDefaultAsync(a => a.Id == request.Id && a.RunnerId == runner.Id, cancellationToken);
        if (runner is null || run is null) throw new NotFoundException("Activity", request.Id.ToString());

        var earlier = await db.Activities.AsNoTracking().Visible(time.GetUtcNow())
            .Where(a => a.RunnerId == runner.Id && a.Id != run.Id && a.LocalDate <= run.LocalDate)
            .OrderByDescending(a => a.StartedAt).Take(Activity.MaxPerRunner).ToListAsync(cancellationToken);
        var onlyRun = !await db.Activities.AsNoTracking().Visible(time.GetUtcNow())
            .AnyAsync(a => a.RunnerId == runner.Id && a.LocalDate == run.LocalDate && a.Id != run.Id, cancellationToken);

        var plan = await PlanOfAsync(runner, run, cancellationToken);
        var since = run.LocalDate.AddDays(-7 * Durability.WindowWeeks);
        var checkIns = plan is null ? [] : await db.SessionCheckIns.AsNoTracking()
            .Where(c => c.SavedPlanId == plan.Id && c.Date >= since && c.Date <= run.LocalDate).ToListAsync(cancellationToken);
        var mine = checkIns.FirstOrDefault(c => c.ActivityId == run.Id)
            ?? (onlyRun ? checkIns.FirstOrDefault(c => !c.IsAdditional && c.Date == run.LocalDate && c.SessionType == run.PlannedSession?.SessionType) : null);
        var result = plan is null || run.PlannedSession?.SessionType != SessionType.Race ? null
            : await db.RaceResults.AsNoTracking().SingleOrDefaultAsync(r => r.SavedPlanId == plan.Id, cancellationToken);

        var before = checkIns.Where(c => c.Date < run.LocalDate).ToList();
        var context = await ContextAsync(runner, run, plan, before, earlier, cancellationToken) with
        {
            CheckIn = mine?.Answers,
            Finished = result is null ? null : result.Outcome == RaceOutcome.Finished,
            OnlyRunThatDay = onlyRun,
        };
        var analysis = RunAnalysis.Of(run, SessionAssessment.Assess(run, allowWindows: onlyRun), context);
        return new(run.Id, analysis, RaceOf(run, analysis, plan, result),
            mine is null ? null : new(mine.Status, mine.Effort, mine.Pain, mine.PainArea, mine.Soreness, mine.Ill, mine.Cramps, mine.Note),
            await ImpactAsync(runner, run, plan, mine, analysis, cancellationToken));
    }

    /// <summary>The plan this run belonged to: matched by the name frozen with it, and for a race by its date.</summary>
    private async Task<SavedPlan?> PlanOfAsync(Runner runner, Activity run, CancellationToken cancellationToken)
    {
        if (run.PlannedSession is not { } planned) return null;
        var plans = await db.SavedPlans.AsNoTracking().Where(p => p.RunnerId == runner.Id).ToListAsync(cancellationToken);
        var covering = plans.Select(p => (Plan: p, SavedPlanSummaries.Of(p, catalogue).RaceDate))
            .Where(p => planned.SessionType == SessionType.Race ? p.RaceDate == run.LocalDate : p.RaceDate >= run.LocalDate)
            .Select(p => p.Plan).OrderBy(p => p.Status == SavedPlanStatus.Active ? 0 : 1).ThenByDescending(p => p.UpdatedAt).ToList();
        return covering.FirstOrDefault(p => p.Name == planned.PlanName) ?? (planned.SessionType == SessionType.Race ? covering.FirstOrDefault() : null);
    }

    private async Task<RunContext> ContextAsync(Runner runner, Activity run, SavedPlan? plan, List<SessionCheckIn> before, List<Activity> earlier, CancellationToken cancellationToken)
    {
        var context = new RunContext(EarlierRuns: earlier, UseHeartRate: runner.HeartRateConsent, MaxHeartRate: runner.MaxHeartRate,
            Efforts: [.. EffortsOf(earlier, before)]);
        if (plan is null || run.PlannedSession is not { } planned) return context;

        var since = run.LocalDate.AddDays(-7 * Durability.WindowWeeks);
        var sessions = builder.BuildPlan(plan, await CoachCalls.ForAsync(db, plan.Id, cancellationToken), plan.Adjustments, run.LocalDate)
            .Weeks.SelectMany(w => w.Sessions).Where(s => s.Date >= since && s.Date < run.LocalDate).ToList();
        var evidence = CoachEvidence.ForWeek(sessions, before, earlier);
        var known = evidence.Where(e => e.IsKnown).ToList();
        var endurance = Durability.Read(Domain.Running.Distance.FromKilometres(planned.DistanceKm), evidence);
        // A long run outside the plan still built endurance.
        var longestUpload = earlier.Where(a => CoachEvidence.MayCount(a) && a.LocalDate >= since && a.LocalDate < run.LocalDate).Select(a => a.DistanceKm).DefaultIfEmpty(0).Max();
        return context with
        {
            LongRunsKnown = known.Count(e => WeeklyAssessments.IsLong(e.Session.Type)),
            LongestKm = Math.Round(Math.Max(endurance.LongestKm, longestUpload), 1),
            Endurance = endurance.Status,
            AnsweredSessions = known.Count,
            SkippedSessions = known.Count(e => e.CheckIn?.Status == CheckInStatus.Skipped),
            HardDaysBefore = known.Where(e => e.Session.Date >= run.LocalDate.AddDays(-7)).Count(LeftTired),
        };
    }

    private static bool LeftTired(RunEvidence e) => WeeklyCoach.FeltHarderThanExpected(e)
        || e.CheckIn is { Soreness: LegSoreness.Heavy } or { Ill: true } or { Pain: PainLevel.ChangedRunning };

    private static IEnumerable<PriorEffort> EffortsOf(List<Activity> earlier, List<SessionCheckIn> before)
    {
        foreach (var run in earlier)
        {
            var hard = run.ProviderRace || run.PlannedSession?.SessionType == SessionType.Race
                || run.PlannedSession?.Title.Contains("time trial", StringComparison.OrdinalIgnoreCase) == true
                || before.Any(c => c.Date == run.LocalDate && c.Effort >= CoachEvidence.HardestEffort && (c.ActivityId == run.Id || c.SessionType == run.PlannedSession?.SessionType));
            foreach (var best in run.BestEfforts) yield return new(new(run.LocalDate, best.DistanceMetres, best.Elapsed), hard);
        }

        foreach (var typed in before.Where(CoachEvidence.IsTimeTrial))
            yield return new(new(typed.Date, typed.DistanceKm!.Value * 1000, typed.Duration!.Value), IsHard: true);
    }

    private static RaceReadingDto? RaceOf(Activity run, RunAnalysis analysis, SavedPlan? plan, RaceResult? result)
    {
        if (analysis.Purpose != SessionPurpose.Race || run.PlannedSession is not { DistanceKm: > 0 } planned) return null;
        return new(plan?.Id, run.LocalDate, planned.DistanceKm, Math.Round(run.DistanceKm / planned.DistanceKm, 4),
            plan?.Inputs.GoalTime.TotalSeconds ?? (planned.GoalPaceSecondsPerKm is { } pace ? Math.Round(pace * planned.DistanceKm) : null),
            result is null ? null : RaceResultDto.From(result, plan?.Inputs.GoalTime));
    }

    private async Task<TrainingImpactDto> ImpactAsync(Runner runner, Activity run, SavedPlan? plan, SessionCheckIn? checkIn, RunAnalysis analysis, CancellationToken cancellationToken)
    {
        if (plan is null) return new(TrainingImpactKind.NoPlan);
        if (analysis.Purpose == SessionPurpose.Race) return new(TrainingImpactKind.PlanFinished);
        if (plan.Prescription is not null) return new(TrainingImpactKind.NothingChanged);

        // The review of a week sets the next one, from check-ins and uploads. A synced run nobody ticked is never read by it.
        var next = run.LocalDate.AddDays(7 - (((int)run.LocalDate.DayOfWeek + 6) % 7));
        var readable = CoachEvidence.MayCount(run) || checkIn is not null;
        var review = await db.CoachWeeks.AsNoTracking().SingleOrDefaultAsync(w => w.SavedPlanId == plan.Id && w.WeekStart == next, cancellationToken);
        if (review is not null)
        {
            // Only what was there when the review was accepted can have been part of it.
            var wasRead = (CoachEvidence.MayCount(run) && run.CreatedAt <= review.CreatedAt) || checkIn?.CreatedAt <= review.CreatedAt;
            return wasRead && review.ToDecision() is { ChangesThePlan: true } change
                ? new(TrainingImpactKind.Applied, change.WeekStart, change.Reasons)
                : new(TrainingImpactKind.NothingChanged);
        }

        var today = CoachCalls.LocalToday(runner, time);
        var raceDate = SavedPlanSummaries.Of(plan, catalogue).RaceDate;
        // Race week is never reviewed, so a run in the week before it isn't promised one.
        return new(TrainingImpactKind.NothingChanged, CountsInReview: readable && plan.Status == SavedPlanStatus.Active && today < next.AddDays(7) && raceDate >= next.AddDays(7));
    }
}
