using StartLine.Domain.Coaching;
using StartLine.Domain.Running;

namespace StartLine.Domain.Plans;

public enum DistanceCategory
{
    FiveK,
    TenK,
    HalfMarathon,
    Marathon,

    /// <summary>Up to 60 km, such as Two Oceans.</summary>
    Ultra,

    /// <summary>Over 60 km, such as Comrades.</summary>
    LongUltra,
}

public enum TrainingPhase
{
    Base,
    Build,
    Peak,
    Taper,
    RaceWeek,
}

public enum SessionType
{
    Easy,
    Recovery,
    EasyWithStrides,
    Hills,
    Fartlek,
    Intervals,
    Tempo,
    CruiseIntervals,
    ProgressionRun,
    RacePace,
    MediumLongRun,
    LongRun,
    LongRunFastFinish,
    LongRunRacePace,
    Shakeout,
    Race,
    Strength,
}

public enum Experience
{
    /// <summary>Running for less than a year, or coming back after a long break.</summary>
    New,
    Regular,

    /// <summary>Several years of consistent training and a few races of this distance.</summary>
    Experienced,
}

/// <summary>How much a plan asks of the runner (generator v5).</summary>
public enum TrainingLevel
{
    Easy,
    Medium,
    Hard,
}

/// <summary>
/// The runner made their plan easier or harder (generator v5): it's built at the new level from this Monday on, starting from
/// the last full week before it. Both distances are the plan's own, never what was recorded.
/// </summary>
/// <param name="FromKm">The planned distance of the last full week before the change.</param>
/// <param name="FromLongRunKm">That week's planned long run.</param>
public sealed record PlanSwitch(DateOnly From, double FromKm, double FromLongRunKm);

/// <param name="Steps">
/// How to run it, step by step (warm-up, the work and its recoveries, cool-down), each with its pace for that week. Built
/// from the same numbers as <see cref="Detail"/>, which stays as the summary.
/// </param>
/// <param name="RunWalk">
/// Run/walk from the start, at this ratio: set on long runs, the ultra medium-long run and race day when the plan uses
/// run/walk (<see cref="RunWalkRules"/>). Null for every other session, and for every plan before version 3.
/// </param>
public sealed record PlannedSession(
    DateOnly Date,
    SessionType Type,
    string Title,
    string Detail,
    string Purpose,
    double DistanceKm,
    PaceZone? Zone,
    SessionStructure? Structure = null,
    IReadOnlyList<StrengthExercise>? Exercises = null,
    SessionSteps? Steps = null,
    RunWalkRatio? RunWalk = null)
{
    /// <summary>The pace this session asked for, once it's in the past (<see cref="PastTraining"/>). Otherwise its zone's pace in the plan.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PaceRange? Target { get; init; }

    /// <summary>The day the plan wrote it on, when the runner has moved it to this one. Known while a plan is put together, never kept or sent.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public DateOnly? MovedFrom { get; init; }

    /// <summary>Another race on the way (<see cref="PrivateSession.Event"/>). Like the race itself it's never eased, moved or swapped. Known while a plan is put together, never kept or sent.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEvent { get; init; }

    internal const string EventStays = "That's a race on its own date, so it stays as it is.";

    /// <summary>How the session is built. Without one, the whole run is meant to sit in <see cref="Zone"/>.</summary>
    public SessionStructure Shape => Structure ?? SessionStructure.Steady;
}

public sealed record PlanWeek(
    int Number,
    DateOnly StartDate,
    TrainingPhase Phase,
    bool IsCutback,
    IReadOnlyList<PlannedSession> Sessions,
    bool IsReplanned = false)
{
    public double PlannedKm => Math.Round(Sessions.Sum(s => s.DistanceKm), 1);
}

public sealed record PlanWarning(string Code, string Message);

public sealed record TrainingPlan(
    Distance RaceDistance,
    DistanceCategory Category,
    DateOnly RaceDate,
    TimeSpan GoalTime,
    DateOnly StartDate,
    IReadOnlyDictionary<PaceZone, PaceRange> Paces,
    IReadOnlyList<PlanWeek> Weeks,
    IReadOnlyList<PlanWarning> Warnings,
    PlanReplan? Replan = null,
    TimeSpan? SuggestedGoal = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<TrainingBreak>? Breaks = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] PlanSwitch? ChangedLevel = null)
{
    /// <summary>Planned runs that were done on another day, already on the day they were run (<see cref="RunOnAnotherDay"/>).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RunOnAnotherDay>? RanElsewhere { get; init; }

    /// <summary>Whether the runner has planned this day off (<see cref="TrainingBreak"/>).</summary>
    public bool IsAway(DateOnly day) => Breaks?.Any(b => b.Covers(day)) == true;
}

/// <param name="GeneratorVersion">
/// Which shape of plan to build, from <see cref="TrainingPlanGenerator.OriginalVersion"/> to
/// <see cref="TrainingPlanGenerator.LatestVersion"/>. A plan keeps the version it was first built with, so a shared link or a
/// saved plan never changes shape part-way through, unless the runner accepts the update in their weekly review.
/// </param>
/// <param name="StartOn">
/// The day the runner wants to start, from <see cref="Today"/> to two weeks before the race. Null: the first Monday on or
/// after <see cref="Today"/>, as every plan before this. Weeks still run Monday to Sunday, so a start mid-week makes a
/// shorter first week with only the runs from that day on.
/// </param>
/// <param name="RunWalk">
/// Run/walk on the long runs and race day: Auto (decided from the goal), On or Off. Version 3 plans and later only;
/// older versions ignore it, so their plans never change.
/// </param>
/// <param name="ReplanGoal">
/// The goal the runner had when they rebuilt the plan. The slower goal a rebuild suggests is worked out from it, once, so
/// agreeing to one never leads to a slower one still. Null: the goal they have now.
/// </param>
/// <param name="RecoveryWeeks">
/// Mondays of weeks that are recovery weeks whatever the pattern says, because the runner is away. The count to the next one
/// starts again after them. Version 3 plans and later only.
/// </param>
/// <param name="Level">How far the plan's distances grow. Version 5 plans and later only.</param>
/// <param name="Workouts">How hard the hard sessions are, when it isn't the same as <paramref name="Level"/>. Version 5 plans and later only.</param>
/// <param name="Switch">Where the plan became easier or harder. Version 5 plans and later only.</param>
public sealed record PlanParameters(
    Distance RaceDistance,
    TimeSpan GoalTime,
    DateOnly RaceDate,
    DateOnly Today,
    IReadOnlyCollection<DayOfWeek> RunDays,
    DayOfWeek LongRunDay,
    double? CurrentWeeklyKm,
    Experience Experience = Experience.Regular,
    IReadOnlyCollection<DayOfWeek>? StrengthDays = null,
    PlanReplan? Replan = null,
    IReadOnlyList<CoachDecision>? Coaching = null,
    int GeneratorVersion = TrainingPlanGenerator.OriginalVersion,
    DateOnly? StartOn = null,
    RunWalkMode RunWalk = RunWalkMode.Auto,
    TimeSpan? ReplanGoal = null,
    IReadOnlyCollection<DateOnly>? RecoveryWeeks = null,
    TrainingLevel Level = TrainingLevel.Medium,
    TrainingLevel? Workouts = null,
    PlanSwitch? Switch = null)
{
    public int RunsPerWeek => RunDays.Where(Enum.IsDefined).Distinct().Count();
}

/// <summary>Why a runner is rebuilding the rest of their plan.</summary>
public enum Setback
{
    /// <summary>A healthy break: a holiday, work, life. Up to about two weeks.</summary>
    MissedTraining,
    Illness,
    Injury,

    /// <summary>Still running, just less than the plan asked for.</summary>
    Behind,
}

/// <summary>
/// "Replan from here": the plan up to <see cref="From"/> stays as it was, and the weeks after it are rebuilt from a
/// volume the runner can manage now. <see cref="RecentWeeklyKm"/> is what they ran last week, if they said.
/// </summary>
public sealed record PlanReplan(DateOnly From, Setback Setback, double? RecentWeeklyKm = null);
