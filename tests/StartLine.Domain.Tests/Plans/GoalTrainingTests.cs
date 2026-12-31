using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Plans;

public class GoalTrainingTests
{
    private static readonly DateOnly Today = new(2027, 1, 4);
    private static readonly DateOnly RaceDay = Today.AddDays(55);
    private static readonly TimeSpan Four = TimeSpan.FromHours(4);
    private static readonly HashSet<DateOnly> Nothing = [];

    private static PrivateStep Step(double km, PaceZone zone, double fast, double slow, string? effort = null) =>
        new(StepKind.Run, km, null, zone, fast, slow, effort, 1, []);

    private static PrivateSession Session(int day, SessionType type, string title, params PrivateStep[] steps) =>
        new(Guid.NewGuid(), Today.AddDays(day), type, title, 5, steps[0].Zone, steps, "Hold 5:20–5:30, no faster.");

    private static PrivatePrescription Plan() => new(1,
    [
        Session(-2, SessionType.Tempo, "Done", Step(8, PaceZone.Tempo, 320, 330)),
        Session(1, SessionType.Easy, "Easy", Step(8, PaceZone.Easy, 400, 430)),
        Session(2, SessionType.CruiseIntervals, "3 × 2 km at 5:20-5:30", new PrivateStep(StepKind.Repeat, null, null, null, null, null, null, 3,
            [Step(2, PaceZone.Tempo, 320, 330, "5:20–5:30"), Step(0.4, PaceZone.Recovery, 450, 480)])),
        Session(6, SessionType.LongRunRacePace, "Long run, 8 km at 5:41–5:46", Step(12, PaceZone.LongRun, 400, 430), Step(8, PaceZone.Race, 341, 346, "goal pace 5:41–5:46")),
        Session(9, SessionType.Intervals, "Intervals", Step(5, PaceZone.Interval, 290, 300)),
        Session(16, SessionType.Tempo, "10 km time trial", Step(10, PaceZone.Race, 300, 310)),
        new(Guid.NewGuid(), RaceDay, SessionType.Race, "Race", 8, PaceZone.Race,
            [Step(5, PaceZone.Race, 351, 356, "10 s/km slower than race pace"), Step(37.195, PaceZone.Race, 341, 346, "5:41–5:46")], "Start at 5:51–5:56."),
    ],
    [new(PaceZone.Easy, 400, 430), new(PaceZone.LongRun, 400, 430), new(PaceZone.Recovery, 450, 480), new(PaceZone.Tempo, 320, 330), new(PaceZone.Interval, 290, 300), new(PaceZone.Race, 341, 346)]);

    private static SavedPlan Saved(PrivatePrescription? plan = null) => SavedPlan.CreatePrivate(Guid.NewGuid(), "Marathon",
        new SavedPlanInputs(null, "Marathon", 42.195, RaceDay, Four, [DayOfWeek.Sunday], DayOfWeek.Sunday, 45, default, [], Today.AddDays(-7)), plan ?? Plan());

    private static void Train(SavedPlan saved, TimeSpan finish, HashSet<DateOnly>? blocked = null, DateOnly? today = null, params PrivateOutlookObservation[] evidence)
    {
        saved.SetRaceAim(finish + TimeSpan.FromSeconds(1));
        saved.TrainForRaceAim(saved.Inputs.GoalTime, today ?? Today, blocked ?? Nothing, evidence);
    }

    private static double Fast(SavedPlan saved, int index, int step = 0) => saved.Prescription!.Sessions[index].Steps[step].FastestSecondsPerKm!.Value;

    [Fact]
    public void A_faster_target_trains_race_pace_tempo_and_intervals_and_leaves_the_rest()
    {
        var saved = Saved(); var before = saved.Prescription!;
        Train(saved, new(3, 45, 0));
        var after = saved.Prescription!;
        foreach (var kept in new[] { 0, 1, 5 }) PrescriptionRevision.Same(after.Sessions[kept], before.Sessions[kept]).ShouldBeTrue();
        // 22 s/km quicker over the race, but only 8 for tempo and intervals.
        Fast(saved, 3, 1).ShouldBe(319);
        after.Sessions[2].Steps[0].Steps[0].FastestSecondsPerKm.ShouldBe(312);
        after.Sessions[2].Steps[0].Steps[1].ShouldBe(before.Sessions[2].Steps[0].Steps[1]);
        Fast(saved, 4).ShouldBe(282);
        after.Paces.Single(p => p.Zone == PaceZone.Tempo).ShouldBe(new(PaceZone.Tempo, 312, 322));
        after.Paces.Single(p => p.Zone == PaceZone.Race).ShouldBe(new(PaceZone.Race, 319, 324));
        after.Paces.Single(p => p.Zone == PaceZone.Easy).ShouldBe(new(PaceZone.Easy, 400, 430));
        after.Sessions[2].Title.ShouldBe("3 × 2 km at 5:12-5:22");
        after.Sessions[2].Notes.ShouldBe("Hold 5:12–5:22, no faster.");
        after.Sessions[3].Title.ShouldBe("Long run, 8 km at 5:19–5:24");
        after.Sessions[3].Steps[1].Effort.ShouldBe("goal pace 5:19–5:24");
        after.Sessions.Zip(before.Sessions).ShouldAllBe(p => Math.Abs(p.First.DistanceKm - p.Second.DistanceKm) < 0.001);
    }

    [Fact]
    public void Race_day_keeps_its_slower_start_and_its_notes()
    {
        var saved = Saved();
        Train(saved, new(3, 45, 0));
        var race = saved.Prescription!.Sessions[^1];
        race.Steps.Select(s => s.FastestSecondsPerKm).ShouldBe([329, 319]);
        race.Steps.Select(s => s.Effort).ShouldBe(["10 s/km slower than race pace", "5:19–5:24"]);
        race.Notes.ShouldBe("Start at 5:29–5:34.");
    }

    [Fact]
    public void Going_back_to_the_first_target_restores_the_plan_exactly_whatever_came_between()
    {
        var saved = Saved(); var before = saved.Prescription!;
        foreach (var finish in new TimeSpan[] { new(3, 50, 0), new(3, 41, 7), new(4, 20, 0), new(3, 58, 30), Four }) Train(saved, finish);
        saved.Prescription!.Sessions.Zip(before.Sessions).ShouldAllBe(p => PrescriptionRevision.Same(p.First, p.Second));
        PrivateCoachPilotRevisionRules.SamePaces(saved.Prescription.Paces, before.Paces).ShouldBeTrue();
        PrivateCoachPilotRevisionRules.SamePaces(saved.WrittenForPilot().Paces, before.Paces).ShouldBeTrue();
        saved.Inputs.GoalTime.ShouldBe(Four);
    }

    [Theory]
    [InlineData(3, 57, 3)]
    [InlineData(3, 45, 8)]
    [InlineData(2, 50, 8)]
    [InlineData(4, 40, -8)]
    public void The_target_alone_moves_tempo_by_eight_seconds_at_most(int hours, int minutes, int faster)
    {
        var saved = Saved();
        Train(saved, new(hours, minutes, 0));
        saved.GoalTraining!.Speed.ShouldBeInRange(Math.Min(faster, faster - 1), Math.Max(faster, faster + (Math.Abs(faster) == 8 ? 0 : 1)));
        // A second target in the same direction adds nothing on top of the limit.
        Train(saved, new(hours, minutes, 30));
        Math.Abs(saved.GoalTraining.Speed).ShouldBeLessThanOrEqualTo(8);
        Fast(saved, 4).ShouldBe(290 - saved.GoalTraining.Speed);
    }

    [Fact]
    public void Tempo_that_is_already_quick_enough_for_the_target_stays()
    {
        var plan = Plan();
        plan = plan with { Paces = [.. plan.Paces.Select(p => p.Zone == PaceZone.Tempo ? new PrivatePace(PaceZone.Tempo, 280, 290) : p)] };
        var saved = Saved(plan);
        Train(saved, new(3, 45, 0));
        saved.GoalTraining!.Speed.ShouldBe(0);
        Fast(saved, 3, 1).ShouldBe(319);
    }

    [Fact]
    public void A_moved_run_keeps_its_paces_and_still_comes_right_with_the_next_target()
    {
        var saved = Saved(); var before = saved.Prescription!;
        Train(saved, new(3, 45, 0), [before.Sessions[2].Date]);
        PrescriptionRevision.Same(saved.Prescription!.Sessions[2], before.Sessions[2]).ShouldBeTrue();
        saved.GoalTraining!.Behind.ShouldHaveSingleItem().SessionId.ShouldBe(before.Sessions[2].Id);
        Train(saved, new(3, 44, 0));
        saved.Prescription.Sessions[2].Steps[0].Steps[0].FastestSecondsPerKm.ShouldBe(312);
        Train(saved, Four);
        PrescriptionRevision.Same(saved.Prescription.Sessions[2], before.Sessions[2]).ShouldBeTrue();
    }

    [Fact]
    public void Late_faster_targets_need_a_result_that_does_not_come_from_a_bad_day()
    {
        var late = RaceDay.AddDays(-35);
        var trial = new PrivateOutlookObservation(Guid.NewGuid(), late, 10, 2700, null, PrivateBenchmarkKind.Benchmark) { Trial = true };
        Should.Throw<DomainException>(() => Train(Saved(), new(3, 45, 0), today: late));
        Should.Throw<DomainException>(() => Train(Saved(), new(3, 45, 0), today: late, evidence: trial with { Hurt = true }));
        var saved = Saved();
        Train(saved, new(3, 45, 0), today: late, evidence: trial);
        saved.GoalTraining!.Speed.ShouldBe(8);
        Should.Throw<DomainException>(() => Train(Saved(), new(3, 45, 0), today: RaceDay.AddDays(-27), evidence: trial));
        Should.Throw<DomainException>(() => Train(Saved(), new(4, 30, 0), today: RaceDay.AddDays(-27)));
    }

    [Fact]
    public void Pace_reviews_count_from_what_the_target_asks_and_a_proven_trial_opens_six_to_four_weeks()
    {
        var saved = Saved();
        Train(saved, new(3, 45, 0));
        var faster = PrivateCoachPilotRevisionRules.Propose(saved.Prescription!, saved.WrittenForPilot(), PilotChangeKind.CalibratePaces, Today, Nothing, paceShiftSeconds: 8);
        faster.Paces.Single(p => p.Zone == PaceZone.Tempo).FastestSecondsPerKm.ShouldBe(304);
        faster.Paces.Single(p => p.Zone == PaceZone.Race).FastestSecondsPerKm.ShouldBe(319);
        var plan = Plan();
        var later = RaceDay.AddDays(-35);
        plan = plan with { Sessions = [.. plan.Sessions, Session(25, SessionType.Tempo, "Tempo", Step(6, PaceZone.Tempo, 320, 330))] };
        Should.Throw<DomainException>(() => PrivateCoachPilotRevisionRules.Propose(plan, plan, PilotChangeKind.CalibratePaces, later, Nothing, paceShiftSeconds: 4));
        PrivateCoachPilotRevisionRules.Propose(plan, plan, PilotChangeKind.CalibratePaces, later, Nothing, paceShiftSeconds: 4, provenByTimeTrial: true)
            .Sessions[^1].Steps[0].FastestSecondsPerKm.ShouldBe(316);
    }

    [Fact]
    public void The_weekly_coach_moves_tempo_and_intervals_but_not_marathon_pace_or_a_time_trial()
    {
        var plan = Plan();
        var after = PrescriptionRevision.Apply(plan, new CoachChange(CoachChangeKind.Paces, Today, PaceShiftSeconds: 6), Today, Nothing);
        after.Sessions[4].Steps[0].FastestSecondsPerKm.ShouldBe(284);
        after.Sessions[2].Title.ShouldBe("3 × 2 km at 5:14-5:24");
        foreach (var kept in new[] { 0, 1, 3, 5, 6 }) PrescriptionRevision.Same(after.Sessions[kept], plan.Sessions[kept]).ShouldBeTrue();
        after.Paces.Single(p => p.Zone == PaceZone.Race).FastestSecondsPerKm.ShouldBe(341);
    }

    [Fact]
    public void The_last_two_weeks_stay_and_only_race_day_moves_in_them()
    {
        var plan = Plan();
        plan = plan with
        {
            Sessions = [.. plan.Sessions, Session(45, SessionType.Tempo, "Tempo", Step(6, PaceZone.Tempo, 320, 330)), Session(49, SessionType.Tempo, "Race pace", Step(5, PaceZone.Race, 341, 346)),
            Session(40, SessionType.Tempo, "Tempo", Step(6, PaceZone.Tempo, 320, 330))]
        };
        var saved = Saved(plan);
        Train(saved, new(3, 45, 0));
        PrescriptionRevision.Same(saved.Prescription!.Sessions[7], plan.Sessions[7]).ShouldBeTrue();
        PrescriptionRevision.Same(saved.Prescription.Sessions[8], plan.Sessions[8]).ShouldBeTrue();
        Fast(saved, 9).ShouldBe(312);
        Fast(saved, 6, 1).ShouldBe(319);
        Train(saved, Four);
        saved.Prescription.Sessions.Zip(plan.Sessions).ShouldAllBe(p => PrescriptionRevision.Same(p.First, p.Second));
    }

    /// <summary>The plan as the old release left it: race pace at the new target everywhere it could reach, tempo as written.</summary>
    private static PrivatePrescription TheOldWay(PrivatePrescription plan, double pace, int skipped = -1)
    {
        PrivateStep At(PrivateStep s) => s.Kind == StepKind.Repeat ? s with { Steps = [.. s.Steps.Select(At)] }
            : s.Zone == PaceZone.Race ? s with { FastestSecondsPerKm = pace, SlowestSecondsPerKm = pace + 5, Effort = "marathon pace" } : s;
        return plan with
        {
            Paces = [.. plan.Paces.Select(p => p.Zone == PaceZone.Race ? new PrivatePace(PaceZone.Race, pace, pace + 5) : p)],
            Sessions = [.. plan.Sessions.Select((s, i) => s.IsTimeTrial || i == skipped ? s : s with { Steps = [.. s.Steps.Select(At)] })],
        };
    }

    [Fact]
    public void A_target_changed_before_moves_were_kept_does_not_slow_tempo_on_the_way_back()
    {
        var quick = Plan();
        quick = quick with
        {
            Paces = [.. quick.Paces.Select(p => p.Zone == PaceZone.Tempo ? new PrivatePace(PaceZone.Tempo, 310, 320) : p)],
        };
        var saved = SavedPlan.CreatePrivate(Guid.NewGuid(), "Marathon", Saved().Inputs.WithGoal(new(3, 45, 0)), TheOldWay(quick, 319));
        Train(saved, Four);
        Fast(saved, 3, 1).ShouldBe(341);
        saved.GoalTraining!.Speed.ShouldBe(0);
        saved.Prescription!.Paces.Single(p => p.Zone == PaceZone.Tempo).FastestSecondsPerKm.ShouldBe(310);
    }

    [Fact]
    public void An_older_change_that_kept_the_first_paces_says_what_the_plan_was_written_for()
    {
        var written = Plan();
        // The old target reached everything but the long run, which the runner had moved.
        var plan = TheOldWay(written, 319, skipped: 3);
        PrescriptionChange[] changes = [new(Today.AddDays(-7), default, CoachChangeKind.MarathonGoal, "", [], written.Paces)];
        var start = GoalTraining.Recover(plan, 13500, changes, null).ShouldNotBeNull();
        var on = GoalTraining.Change(plan, start, 13500, 13200, Today, Nothing).Plan;
        on.Sessions[3].Steps[1].FastestSecondsPerKm.ShouldBe(312);
        on.Sessions[6].Steps[1].FastestSecondsPerKm.ShouldBe(312);
        on.Sessions[4].Steps[0].FastestSecondsPerKm.ShouldBe(282);
        var back = GoalTraining.Change(plan, start, 13500, 14400, Today, Nothing).Plan;
        back.Sessions[3].Steps[1].FastestSecondsPerKm.ShouldBe(341);
        back.Sessions[4].Steps[0].FastestSecondsPerKm.ShouldBe(290);
        PrivateCoachPilotRevisionRules.SamePaces(back.Paces, written.Paces).ShouldBeTrue();
    }

    [Fact]
    public void Race_pace_the_old_weekly_coach_moved_is_set_by_the_new_target_not_added_to()
    {
        var written = Plan();
        var plan = TheOldWay(written, 333);
        var start = GoalTraining.Recover(plan, 14400, [new(Today.AddDays(-7), default, CoachChangeKind.Paces, "", [], written.Paces)], null);
        GoalTraining.Change(plan, start, 14400, 13800, Today, Nothing).Plan.Sessions[3].Steps[1].FastestSecondsPerKm.ShouldBe(327);
        // Now it leaves race pace alone, so there's nothing to recover.
        GoalTraining.Recover(written, 14400, [new(Today.AddDays(-7), default, CoachChangeKind.Paces, "", [], written.Paces)], written).ShouldBeNull();
    }

    [Fact]
    public void A_long_run_the_coach_rewrote_after_the_target_changed_moves_once_not_twice()
    {
        var plan = Plan();
        plan = plan with { Sessions = [.. plan.Sessions, Session(12, SessionType.LongRun, "Long run", Step(24, PaceZone.LongRun, 400, 430)), Session(13, SessionType.LongRunRacePace, "Long run", Step(18, PaceZone.LongRun, 400, 430), Step(6, PaceZone.Race, 341, 346))] };
        var saved = Saved(plan);
        Train(saved, new(3, 45, 0), [Today.AddDays(12), Today.AddDays(13)]);
        // An easy long run has nothing to catch up on.
        saved.GoalTraining!.Behind.ShouldHaveSingleItem().SessionId.ShouldBe(plan.Sessions[8].Id);
        var now = saved.Prescription!;
        var blocks = WeeklyOperations.AsLongRun(now.Sessions[8], LongRunFormat.MarathonPaceBlocks, now.Paces);
        saved.ReviseByCoach(now with { Sessions = [.. now.Sessions.Select(s => s.Id == blocks.Id ? blocks : s)] },
            new(Today, default, CoachChangeKind.MarathonBlock, "", [now.Sessions[8]], now.Paces), Today);
        saved.GoalTraining.Behind.ShouldBeEmpty();
        Train(saved, new(3, 40, 0));
        saved.Prescription!.Sessions[8].Steps[1].Steps[0].FastestSecondsPerKm.ShouldBe(312);
    }

    [Theory]
    [InlineData(3, 45, 334, "steady, no quicker than 5:34/km")]
    [InlineData(4, 20, 384, "steady, no quicker than 6:24/km")]
    public void A_steady_finish_follows_race_pace_and_its_words_follow_it(int hours, int minutes, double fastest, string words)
    {
        var plan = Plan();
        var progression = WeeklyOperations.AsLongRun(Session(12, SessionType.LongRun, "Long run", Step(24, PaceZone.LongRun, 400, 430)), LongRunFormat.Progression, plan.Paces);
        plan = plan with { Sessions = [.. plan.Sessions, progression] };
        var saved = Saved(plan);
        Train(saved, new(hours, minutes, 0));
        var finish = saved.Prescription!.Sessions[7].Steps[1];
        (finish.FastestSecondsPerKm, finish.Effort).ShouldBe((fastest, words));
        PrivateCoachPilotRevisionRules.Propose(saved.Prescription, saved.WrittenForPilot(), PilotChangeKind.CalibratePaces, Today, Nothing, paceShiftSeconds: 2).Sessions[7].Steps[1].ShouldBe(finish);
        Train(saved, Four);
        PrescriptionRevision.Same(saved.Prescription.Sessions[7], progression).ShouldBeTrue();
    }
}
