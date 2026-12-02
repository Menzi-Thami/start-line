using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Plans;

/// <summary>A planned run becomes a watch workout exactly as planned, or is refused with a reason a runner can act on.</summary>
public sealed class StructuredWorkoutTests
{
    private static readonly DateOnly Day = new(2026, 12, 8);

    private static PaceRange Paces(double fastest, double slowest) =>
        new(Pace.FromSecondsPerKilometre(fastest), Pace.FromSecondsPerKilometre(slowest));

    private static readonly PaceRange Easy = Paces(375, 415);
    private static readonly PaceRange Tempo = Paces(300, 315);

    // The handover's fixture: 3 × 6 min tempo with 2 min jogs, 2 km warm-up, 3,576 m cool-down.
    private static PlannedSession TempoSession() => new(Day, SessionType.Tempo, "3 × 6 min Tempo", "detail", "purpose", 10, PaceZone.Tempo,
        Steps: new SessionSteps([
            new SessionStep(StepKind.WarmUp, DistanceKm: 2, Zone: PaceZone.Easy, Pace: Easy),
            new SessionStep(StepKind.Repeat, Times: 3, Block: new SessionSteps([
                new SessionStep(StepKind.Run, Duration: TimeSpan.FromSeconds(360), Zone: PaceZone.Tempo, Pace: Tempo),
                new SessionStep(StepKind.Recover, Duration: TimeSpan.FromSeconds(120), Zone: PaceZone.Easy, Pace: Easy, Effort: "Easy jog"),
            ])),
            new SessionStep(StepKind.CoolDown, DistanceKm: 3.576, Zone: PaceZone.Easy, Pace: Easy),
        ]));

    [Fact]
    public void The_tempo_fixture_keeps_every_stage_repeat_and_band_exactly()
    {
        var workout = StructuredWorkout.From(TempoSession()).Workout.ShouldNotBeNull();

        workout.Nodes.Count.ShouldBe(3);
        workout.StepCount.ShouldBe(5);
        var warm = workout.Nodes[0].Stage.ShouldNotBeNull();
        warm.Intensity.ShouldBe(WorkoutIntensity.WarmUp);
        warm.DurationKind.ShouldBe(WorkoutDurationKind.Distance);
        warm.DurationValue.ShouldBe(2000);
        warm.Target!.Low.ShouldBe(2.409639, 0.000001);
        warm.Target.High.ShouldBe(2.666667, 0.000001);

        var repeat = workout.Nodes[1];
        repeat.IsRepeat.ShouldBeTrue();
        repeat.Times.ShouldBe(3);
        repeat.Block!.Count.ShouldBe(2);
        repeat.Block[0].Intensity.ShouldBe(WorkoutIntensity.Interval);
        repeat.Block[0].DurationKind.ShouldBe(WorkoutDurationKind.Time);
        repeat.Block[0].DurationValue.ShouldBe(360);
        repeat.Block[0].Target!.Low.ShouldBe(3.174603, 0.000001);
        repeat.Block[0].Target!.High.ShouldBe(3.333333, 0.000001);
        repeat.Block[1].Intensity.ShouldBe(WorkoutIntensity.Recovery);
        repeat.Block[1].DurationValue.ShouldBe(120);
        repeat.Block[1].Name.ShouldBe("Easy jog");

        var cool = workout.Nodes[2].Stage.ShouldNotBeNull();
        cool.Intensity.ShouldBe(WorkoutIntensity.CoolDown);
        // The stored distance, not the 3.6 km shown on screen.
        cool.DurationValue!.Value.ShouldBe(3576, 0.0001);
    }

    [Fact]
    public void A_jog_back_down_with_no_time_is_an_open_lap_and_a_climb_without_pace_has_no_target()
    {
        var hills = new PlannedSession(Day, SessionType.Hills, "Hill repeats", "d", "p", 8, PaceZone.Interval, Steps: new SessionSteps([
            new SessionStep(StepKind.WarmUp, DistanceKm: 2, Zone: PaceZone.Easy, Pace: Easy),
            new SessionStep(StepKind.Repeat, Times: 8, Block: new SessionSteps([
                new SessionStep(StepKind.Run, Duration: TimeSpan.FromSeconds(60), Zone: PaceZone.Interval, Effort: "Uphill, hard but controlled"),
                new SessionStep(StepKind.Recover, Effort: "Jog back down"),
            ])),
        ]));

        var workout = StructuredWorkout.From(hills).Workout.ShouldNotBeNull();

        var block = workout.Nodes[1].Block!;
        block[0].Target.ShouldBeNull();
        block[0].Note.ShouldBe("Uphill, hard but controlled");
        block[1].DurationKind.ShouldBe(WorkoutDurationKind.Open);
        block[1].DurationValue.ShouldBeNull();
        block[1].Name.ShouldBe("Jog back down");
    }

    [Fact]
    public void Every_generated_run_of_every_distance_converts()
    {
        foreach (var (km, minutes) in new[] { (5.0, 25), (10.0, 52), (21.0975, 115), (42.195, 240), (56.0, 390), (90.0, 660) })
        {
            var plan = TrainingPlanGenerator.Generate(new PlanParameters(
                Distance.FromKilometres(km), TimeSpan.FromMinutes(minutes), new DateOnly(2027, 3, 28), new DateOnly(2026, 10, 8),
                [DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Saturday, DayOfWeek.Sunday], DayOfWeek.Sunday, 40,
                StrengthDays: [DayOfWeek.Monday]));
            foreach (var session in plan.Weeks.SelectMany(w => w.Sessions))
            {
                var conversion = StructuredWorkout.From(session);
                if (session.Type == SessionType.Strength) conversion.Workout.ShouldBeNull();
                else conversion.Workout.ShouldNotBeNull($"{km} km plan, {session.Date} {session.Type}: {conversion.Reason}");
            }
        }
    }

    [Fact]
    public void Strength_and_runs_saved_without_steps_are_refused_with_a_reason()
    {
        var strength = new PlannedSession(Day, SessionType.Strength, "Strength", "d", "p", 0, null);
        var legacy = new PlannedSession(Day, SessionType.Easy, "Easy run", "d", "p", 8, PaceZone.Easy);

        StructuredWorkout.From(strength).Reason.ShouldNotBeNull().ShouldContain("Only running sessions");
        StructuredWorkout.From(legacy).Reason.ShouldNotBeNull().ShouldContain("saved before");
    }

    [Fact]
    public void Nested_repeats_impossible_paces_and_empty_stages_are_refused_not_coerced()
    {
        static PlannedSession With(params SessionStep[] steps) => new(Day, SessionType.Intervals, "Intervals", "d", "p", 8, PaceZone.Interval, Steps: new SessionSteps(steps));
        var inner = new SessionStep(StepKind.Repeat, Times: 2, Block: new SessionSteps([new SessionStep(StepKind.Run, DistanceKm: 0.4, Pace: Tempo)]));

        StructuredWorkout.From(With(new SessionStep(StepKind.Repeat, Times: 2, Block: new SessionSteps([inner])))).Reason.ShouldNotBeNull().ShouldContain("inside repeats");
        StructuredWorkout.From(With(new SessionStep(StepKind.Run, DistanceKm: 1, Pace: Paces(60, 70)))).Workout.ShouldBeNull();
        StructuredWorkout.From(With(new SessionStep(StepKind.Run, DistanceKm: 1, Pace: Paces(320, 300)))).Workout.ShouldBeNull();
        StructuredWorkout.From(With(new SessionStep(StepKind.Run, DistanceKm: -1))).Workout.ShouldBeNull();
        StructuredWorkout.From(With(new SessionStep(StepKind.Run, DistanceKm: double.NaN))).Workout.ShouldBeNull();
        StructuredWorkout.From(With(new SessionStep(StepKind.Run))).Workout.ShouldBeNull();
        StructuredWorkout.From(With(new SessionStep(StepKind.Repeat, Times: 0, Block: new SessionSteps([new SessionStep(StepKind.Run, DistanceKm: 1)])))).Reason.ShouldNotBeNull().ShouldContain("1 to 99");
        StructuredWorkout.From(With(new SessionStep(StepKind.Repeat, Times: 100, Block: new SessionSteps([new SessionStep(StepKind.Run, DistanceKm: 1)])))).Workout.ShouldBeNull();
        StructuredWorkout.From(With(new SessionStep(StepKind.Repeat, Times: 3, Block: new SessionSteps([])))).Reason.ShouldNotBeNull().ShouldContain("no stages");
    }

    [Fact]
    public void A_run_needing_more_steps_than_a_watch_file_holds_is_refused_rather_than_cut_short()
    {
        var steps = Enumerable.Range(0, StructuredWorkout.MaxSteps + 1).Select(_ => new SessionStep(StepKind.Run, DistanceKm: 0.2, Pace: Tempo)).ToArray();
        var session = new PlannedSession(Day, SessionType.Fartlek, "Fartlek", "d", "p", 10, PaceZone.Interval, Steps: new SessionSteps(steps));

        StructuredWorkout.From(session).Reason.ShouldNotBeNull().ShouldContain($"{StructuredWorkout.MaxSteps + 1} steps");
    }
}
