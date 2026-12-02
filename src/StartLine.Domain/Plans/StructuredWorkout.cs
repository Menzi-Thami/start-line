using StartLine.Domain.Running;

namespace StartLine.Domain.Plans;

/// <summary>How hard a stage is, in the words a watch uses.</summary>
public enum WorkoutIntensity
{
    WarmUp,
    Active,
    Interval,
    Recovery,
    CoolDown,
}

/// <summary>How a stage ends: after a time, after a distance, or when the runner presses lap.</summary>
public enum WorkoutDurationKind
{
    Time,
    Distance,
    Open,
}

/// <summary>A speed band in metres a second: <see cref="Low"/> is the slower end of the pace range.</summary>
public sealed record SpeedTarget(double Low, double High)
{
    /// <summary>1000 / slowest s per km to 1000 / fastest s per km. No rounding: display rounding happens elsewhere.</summary>
    public static SpeedTarget From(PaceRange pace)
    {
        ArgumentNullException.ThrowIfNull(pace);
        return new(1000 / pace.Slowest.SecondsPerKilometre, 1000 / pace.Fastest.SecondsPerKilometre);
    }
}

/// <summary>One stage of a workout as a watch runs it. <see cref="DurationValue"/> is seconds or metres; null when open.</summary>
public sealed record WorkoutStage(
    WorkoutIntensity Intensity,
    WorkoutDurationKind DurationKind,
    double? DurationValue,
    SpeedTarget? Target,
    string Name,
    string? Note);

/// <summary>A stage, or a block of stages done <see cref="Times"/> times. Repeats are never nested.</summary>
public sealed record WorkoutNode(WorkoutStage? Stage, int Times = 1, IReadOnlyList<WorkoutStage>? Block = null)
{
    public bool IsRepeat => Block is not null;
}

/// <summary>
/// One planned run as an ordered, watch-ready workout: the single mapping a .FIT file and any future Garmin publish are
/// both made from, built from the session's own <see cref="SessionSteps"/> (never its words). Every repeat, its count and
/// each stage's exact distance, time and pace band are kept as planned.
/// </summary>
public sealed record StructuredWorkout(string Name, DateOnly Date, SessionType Type, IReadOnlyList<WorkoutNode> Nodes)
{
    /// <summary>
    /// Steps a file may hold, counting a repeat's own step. Garmin watches take far more, but older models stop at 50 and a
    /// Taperday run never needs that many, so a run that would need more is refused rather than cut short.
    /// </summary>
    public const int MaxSteps = 50;

    /// <summary>Repeats beyond this are almost certainly a mistake in the plan, not a workout.</summary>
    public const int MaxRepeats = 99;

    /// <summary>Longer than any single stage Taperday plans: 12 hours, or 200 km.</summary>
    public const double MaxStageSeconds = 12 * 3600;
    public const double MaxStageMetres = 200_000;

    /// <summary>Paces outside 2:00–20:00 per km can't be a running target.</summary>
    public const double FastestSecondsPerKm = 120;
    public const double SlowestSecondsPerKm = 1200;

    /// <summary>Steps the encoded file holds: each stage, plus one for every repeat.</summary>
    public int StepCount => Nodes.Sum(node => node.IsRepeat ? node.Block!.Count + 1 : 1);

    /// <summary>The session as a workout, or why it can't be one. Strength, rest and runs with no steps can't.</summary>
    public static WorkoutConversion From(PlannedSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.Type == SessionType.Strength || session.Zone is null)
            return WorkoutConversion.Refused("Only running sessions can be sent to a watch. Strength and rest days stay in Taperday.");
        if (session.Steps is not { Count: > 0 } steps)
            return WorkoutConversion.Refused("This run was saved before Taperday kept its stages, so there's nothing exact to send. Open the plan again to refresh it.");

        var nodes = new List<WorkoutNode>();
        foreach (var step in steps)
        {
            if (step.Kind == StepKind.Repeat)
            {
                if (step.Block is not { Count: > 0 } block)
                    return WorkoutConversion.Refused("A repeat in this run has no stages to repeat.");
                if (step.Times is < 1 or > MaxRepeats)
                    return WorkoutConversion.Refused($"A repeat must run 1 to {MaxRepeats} times.");
                var stages = new List<WorkoutStage>();
                foreach (var inner in block)
                {
                    if (inner.Kind == StepKind.Repeat)
                        return WorkoutConversion.Refused("Repeats inside repeats can't go to a watch file yet.");
                    if (Stage(inner, inRepeat: true) is not { } stage) return Invalid(inner);
                    stages.Add(stage);
                }

                nodes.Add(new WorkoutNode(null, step.Times, stages));
            }
            else
            {
                if (Stage(step, inRepeat: false) is not { } stage) return Invalid(step);
                nodes.Add(new WorkoutNode(stage));
            }
        }

        var workout = new StructuredWorkout(session.Title, session.Date, session.Type, nodes);
        return workout.StepCount > MaxSteps
            ? WorkoutConversion.Refused($"This run has {workout.StepCount} steps; a watch file holds {MaxSteps} at most.")
            : WorkoutConversion.Ok(workout);
    }

    private static WorkoutConversion Invalid(SessionStep step) =>
        WorkoutConversion.Refused($"The {step.Kind} stage has a distance, time or pace a watch can't use.");

    private static WorkoutStage? Stage(SessionStep step, bool inRepeat)
    {
        if (step.DistanceKm is not null && step.Duration is not null) return null;
        var (kind, value) = (step.DistanceKm, step.Duration) switch
        {
            ({ } km, _) => (WorkoutDurationKind.Distance, (double?)(km * 1000)),
            (_, { } time) => (WorkoutDurationKind.Time, (double?)time.TotalSeconds),
            // Only a recovery may be open ("jog back down"): the runner presses lap when they're back.
            _ when step.Kind == StepKind.Recover => (WorkoutDurationKind.Open, (double?)null),
            _ => (WorkoutDurationKind.Open, (double?)double.NaN),
        };
        if (value is { } v && (!double.IsFinite(v) || v <= 0 || v > (kind == WorkoutDurationKind.Time ? MaxStageSeconds : MaxStageMetres)))
            return null;

        SpeedTarget? target = null;
        if (step.Pace is { } pace)
        {
            var (fast, slow) = (pace.Fastest.SecondsPerKilometre, pace.Slowest.SecondsPerKilometre);
            if (!double.IsFinite(fast) || !double.IsFinite(slow) || fast > slow || fast < FastestSecondsPerKm || slow > SlowestSecondsPerKm)
                return null;
            target = SpeedTarget.From(pace);
        }

        var intensity = step.Kind switch
        {
            StepKind.WarmUp => WorkoutIntensity.WarmUp,
            StepKind.CoolDown => WorkoutIntensity.CoolDown,
            StepKind.Recover => WorkoutIntensity.Recovery,
            _ => inRepeat ? WorkoutIntensity.Interval : WorkoutIntensity.Active,
        };
        var name = step.Kind switch
        {
            StepKind.WarmUp => "Warm-up",
            StepKind.CoolDown => "Cool-down",
            StepKind.Recover => string.IsNullOrWhiteSpace(step.Effort) ? "Recover" : step.Effort!,
            _ => step.Zone is { } zone ? ZoneName(zone) : "Run",
        };
        var note = step.Kind == StepKind.Recover ? null : string.IsNullOrWhiteSpace(step.Effort) ? null : step.Effort;
        return new WorkoutStage(intensity, kind, value, target, name, note);
    }

    private static string ZoneName(PaceZone zone) => zone switch
    {
        PaceZone.LongRun => "Long run",
        PaceZone.Race => "Race pace",
        _ => zone.ToString(),
    };
}

/// <summary>A workout, or the reason a runner can act on when there isn't one.</summary>
public sealed record WorkoutConversion(StructuredWorkout? Workout, string? Reason)
{
    public static WorkoutConversion Ok(StructuredWorkout workout) => new(workout, null);

    public static WorkoutConversion Refused(string reason) => new(null, reason);
}
