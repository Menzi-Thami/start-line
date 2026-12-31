using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Application.Features.Plans;

public sealed record TrainingPlanDto(
    RaceSummaryDto Race,
    DistanceCategory Category,
    TimeSpan GoalTime,
    double GoalPaceSecondsPerKm,
    DateOnly StartDate,
    IReadOnlyList<PaceZoneDto> Paces,
    IReadOnlyList<PlanWeekDto> Weeks,
    IReadOnlyList<PlanWarningDto> Warnings,
    ReplanDto? Replan = null,
    TimeSpan? SuggestedGoal = null,
    GoalOutlookDto? Outlook = null, IReadOnlyList<SessionRevision>? Adjustments = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsPrivate { get; init; }

    /// <summary>Time off the runner planned, oldest first. The weeks already allow for it.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<BreakDto>? Breaks { get; init; }

    /// <summary>Planned runs done on another day. The weeks already have them on the day they were run.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RanElsewhereDto>? RanElsewhere { get; init; }

    public static TrainingPlanDto From(TrainingPlan plan, RaceSummaryDto race, GoalOutlook? outlook = null)
    {
        ArgumentNullException.ThrowIfNull(plan);

        return new(
            race,
            plan.Category,
            plan.GoalTime,
            Math.Round(Pace.Of(plan.RaceDistance, plan.GoalTime).SecondsPerKilometre, 1),
            plan.StartDate,
            [.. plan.Paces.OrderBy(p => p.Key).Select(p => new PaceZoneDto(
                p.Key,
                Math.Round(p.Value.Fastest.SecondsPerKilometre),
                Math.Round(p.Value.Slowest.SecondsPerKilometre)))],
            [.. plan.Weeks.Select(w => new PlanWeekDto(
                w.Number,
                w.StartDate,
                w.Phase,
                w.IsCutback,
                w.PlannedKm,
                [.. w.Sessions.Select(s => new SessionDto(s.Date, s.Type, s.Title, s.Detail, s.Purpose, s.DistanceKm, s.Zone,
                    [.. (s.Exercises ?? []).Select(e => new StrengthExerciseDto(e.Exercise, e.Sets, e.Reps, e.Unit, e.Summary))],
                    s.Steps?.Select(SessionStepDto.From).ToList() ?? [],
                    s.RunWalk is { } ratio ? new RunWalkDto(ratio.RunSeconds, ratio.WalkSeconds) : null)
                    { TargetPace = s is { Target: { } target, Zone: { } zone } ? new PaceZoneDto(zone, Math.Round(target.Fastest.SecondsPerKilometre), Math.Round(target.Slowest.SecondsPerKilometre)) : null })],
                w.IsReplanned, WeekGuidance.For(w)))],
            [.. plan.Warnings.Select(w => new PlanWarningDto(w.Code, w.Message))],
            plan.Replan is { } replan ? new ReplanDto(replan.From, replan.Setback, replan.RecentWeeklyKm) : null,
            plan.SuggestedGoal,
            outlook is null ? null : GoalOutlookDto.From(outlook))
        {
            Breaks = plan.Breaks is { } breaks ? [.. breaks.Select(b => BreakDto.Of(b, breaks))] : null,
            RanElsewhere = plan.RanElsewhere is { } done ? [.. done.Select(r => new RanElsewhereDto(r.Planned, r.Ran, r.Session.Type))] : null,
        };
    }
}

/// <summary>A run that was planned on one day and done on another. Taking its tick back returns it to its planned day.</summary>
public sealed record RanElsewhereDto(DateOnly Planned, DateOnly Ran, SessionType Type);

/// <summary>A break as the runner planned it: away from <c>From</c>, training again on <c>Back</c>.</summary>
/// <param name="Return">How the plan takes them back.</param>
/// <param name="EnteredOn">Set when they only said so after it had begun, so it can still be taken back.</param>
public sealed record BreakDto(Guid Id, DateOnly From, DateOnly Back, BreakReason Reason, BreakActivity Activity, IReadOnlyList<DayOfWeek>? Days, BreakReturn Return, DateOnly? WelcomedBack, DateOnly? EnteredOn)
{
    public static BreakDto Of(TrainingBreak rest, IReadOnlyList<TrainingBreak> all) =>
        new(rest.Id, rest.From, rest.Back, rest.Reason, rest.Activity, rest.Days, TrainingBreaks.For(rest, all).Kind, rest.WelcomedBack, rest.EnteredOn);
}

/// <summary>
/// The coach's read on the goal: <c>Verdict</c> and a <c>Summary</c> sentence, the <c>Reasons</c> behind it in plain words,
/// and a <c>SuggestedGoal</c> when the runner is ahead of their goal or it's at risk. <c>FitnessToday</c> is the race time
/// the evidence points to. It never changes the plan.
/// </summary>
public sealed record GoalOutlookDto(
    GoalVerdict Verdict,
    string Summary,
    IReadOnlyList<OutlookReasonDto> Reasons,
    TimeSpan? SuggestedGoal,
    TimeSpan? FitnessToday,
    GoalFeasibility Feasibility = GoalFeasibility.InsufficientEvidence,
    IReadOnlyList<GoalFactor>? Factors = null,
    IReadOnlyList<GoalOption>? Options = null,
    IReadOnlyList<GoalStep>? Steps = null)
{
    public static GoalOutlookDto From(GoalOutlook outlook)
    {
        ArgumentNullException.ThrowIfNull(outlook);
        return new(outlook.Verdict, outlook.Summary, [.. outlook.Reasons.Select(r => new OutlookReasonDto(r.Code, r.Message))], outlook.SuggestedGoal, outlook.FitnessToday,
            outlook.Feasibility, outlook.Factors, outlook.Options, outlook.Steps);
    }
}

public sealed record OutlookReasonDto(string Code, string Message);

public sealed record RaceSummaryDto(string? Slug, string Name, DateOnly Date, double DistanceKm);

public sealed record PaceZoneDto(PaceZone Zone, double FastestSecondsPerKm, double SlowestSecondsPerKm);

public sealed record PlanWeekDto(
    int Number,
    DateOnly StartDate,
    TrainingPhase Phase,
    bool IsCutback,
    double PlannedKm,
    IReadOnlyList<SessionDto> Sessions,
    bool IsReplanned = false, string? Guidance = null);

/// <summary>The plan was rebuilt from <c>From</c> after a setback; weeks before then are as first planned.</summary>
public sealed record ReplanDto(DateOnly From, Setback Setback, double? RecentWeeklyKm);

public sealed record SessionDto(
    DateOnly Date,
    SessionType Type,
    string Title,
    string Detail,
    string Purpose,
    double DistanceKm,
    PaceZone? Zone,
    IReadOnlyList<StrengthExerciseDto> Exercises,
    IReadOnlyList<SessionStepDto> Steps,
    RunWalkDto? RunWalk = null)
{
    /// <summary>What a session already behind the runner asked for, when the plan has changed since. Otherwise the plan's pace for its zone.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PaceZoneDto? TargetPace { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? PrescriptionId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? TargetRpe { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public GymClass? Gym { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool GymDone { get; init; }
}

/// <summary>Run/walk from the start: run for <c>RunSeconds</c>, walk for <c>WalkSeconds</c>, and repeat. Null when the session is run throughout.</summary>
public sealed record RunWalkDto(int RunSeconds, int WalkSeconds);

/// <summary>
/// One step of a session, the way a runner follows it on the day: a distance (<c>DistanceKm</c>) or a time
/// (<c>DurationSeconds</c>), at a pace range (<c>FastestSecondsPerKm</c> to <c>SlowestSecondsPerKm</c>) or, where a pace says
/// little, by feel (<c>Effort</c>). A <c>Repeat</c> step does its <c>Steps</c> <c>Times</c> times.
/// </summary>
public sealed record SessionStepDto(
    StepKind Kind,
    double? DistanceKm,
    double? DurationSeconds,
    PaceZone? Zone,
    double? FastestSecondsPerKm,
    double? SlowestSecondsPerKm,
    string? Effort,
    int Times,
    IReadOnlyList<SessionStepDto> Steps)
{
    public static SessionStepDto From(SessionStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return new(
            step.Kind,
            step.DistanceKm is { } km ? Math.Round(km, 2) : null,
            step.Duration?.TotalSeconds,
            step.Zone,
            step.Pace is { } fastest ? Math.Round(fastest.Fastest.SecondsPerKilometre) : null,
            step.Pace is { } slowest ? Math.Round(slowest.Slowest.SecondsPerKilometre) : null,
            step.Effort,
            step.Times,
            step.Block?.Select(From).ToList() ?? []);
    }
}

/// <summary>
/// One move in a strength session, listed in the order to do them; <c>Reps</c> counts seconds when the unit is a hold.
/// <c>Summary</c> is the same in words ("3 × 8 reverse lunges each leg"), for calendars.
/// </summary>
public sealed record StrengthExerciseDto(Exercise Exercise, int Sets, int Reps, RepUnit Unit, string Summary);

public sealed record PlanWarningDto(string Code, string Message);
