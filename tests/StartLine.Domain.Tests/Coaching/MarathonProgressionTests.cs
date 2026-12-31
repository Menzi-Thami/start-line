using Shouldly;
using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Coaching;

public class MarathonProgressionTests
{
    [Fact]
    public void Choosing_sub_340_retargets_only_future_unprotected_marathon_work()
    {
        var today = new DateOnly(2027, 1, 4);
        var target = TimeSpan.FromMinutes(239);
        var raceDate = today.AddDays(56);
        PrivateSession Run(int days, SessionType type, double km, PaceZone zone) =>
            new(Guid.NewGuid(), today.AddDays(days), type, "Run", 4, zone,
                [new PrivateStep(StepKind.Run, km, null, zone, 340, 345, "steady", 1, [])]);
        var past = Run(-1, SessionType.RacePace, 6, PaceZone.Race);
        var easy = Run(2, SessionType.Easy, 8, PaceZone.Easy);
        var workout = Run(6, SessionType.LongRunRacePace, 22, PaceZone.Race);
        var moved = Run(10, SessionType.RacePace, 8, PaceZone.Race);
        var race = Run(56, SessionType.Race, 42.195, PaceZone.Race) with { Title = "Race at 5:40–5:45" };
        var finish = Run(13, SessionType.LongRunFastFinish, 4, PaceZone.Race) with { Title = "Finish at 5:40-5:45", Notes = "Easy at 6:20–6:40 first" };
        var trial = Run(20, SessionType.Tempo, 10, PaceZone.Race) with { Title = "10 km time trial" };
        var plan = new PrivatePrescription(1, [past, easy, workout, moved, race, finish, trial], [new PrivatePace(PaceZone.Race, 340, 345)]);
        var inputs = new SavedPlanInputs(null, "Marathon", 42.195, raceDate, target, [DayOfWeek.Sunday],
            DayOfWeek.Sunday, 45, default, [], today.AddDays(-7));
        var saved = SavedPlan.CreatePrivate(Guid.NewGuid(), "Marathon", inputs, plan);
        saved.SetRaceAim(TimeSpan.FromMinutes(220));
        var blocked = new HashSet<DateOnly> { moved.Date };
        Should.Throw<DomainException>(() => saved.TrainForRaceAim(target, raceDate.AddDays(-41), blocked));
        Should.Throw<DomainException>(() => saved.TrainForRaceAim(target, raceDate.AddDays(-27), blocked));
        var supported = SavedPlan.CreatePrivate(Guid.NewGuid(), "Marathon", inputs, plan);
        supported.SetRaceAim(TimeSpan.FromMinutes(220));
        supported.TrainForRaceAim(target, raceDate.AddDays(-28), blocked,
            [new PrivateOutlookObservation(Guid.NewGuid(), today, 10, 2700, null, PrivateBenchmarkKind.Benchmark, Detected: true)]);
        supported.Inputs.GoalTime.ShouldBe(TimeSpan.FromSeconds(13199));
        saved.TrainForRaceAim(target, today, blocked);
        saved.Inputs.GoalTime.ShouldBe(TimeSpan.FromSeconds(13199));
        var updated = saved.Prescription.ShouldNotBeNull();
        updated.Sessions[0].ShouldBe(past);
        updated.Sessions[1].ShouldBe(easy);
        updated.Sessions[2].Steps.Single().FastestSecondsPerKm.ShouldBe(313);
        updated.Sessions[2].DistanceKm.ShouldBe(22);
        updated.Sessions[3].ShouldBe(moved);
        updated.Sessions[4].Steps.Single().FastestSecondsPerKm.ShouldBe(313);
        updated.Sessions[4].Title.ShouldBe(race.Title);
        updated.Sessions[5].Steps.Single().FastestSecondsPerKm.ShouldBe(313);
        updated.Sessions[5].Title.ShouldBe("Finish at 5:13-5:18");
        updated.Sessions[5].Notes.ShouldBe(finish.Notes);
        updated.Sessions[6].ShouldBe(trial);
        Should.Throw<DomainException>(() => saved.TrainForRaceAim(target, today, blocked));
    }

    [Fact]
    public void Marathon_build_needs_two_good_weeks_and_uses_one_change_at_a_time()
    {
        var monday = new DateOnly(2027, 1, 4);
        var today = monday.AddDays(6);
        var goal = TimeSpan.FromMinutes(225);
        var blocked = new HashSet<DateOnly>();
        PrivateSession Run(int day, SessionType type, double km, PaceZone zone) =>
            new(Guid.NewGuid(), monday.AddDays(day), type, "Run", 4, zone,
                [new PrivateStep(StepKind.Run, km, null, zone, 320, 325, "steady", 1, [])]);
        var past = Run(6, SessionType.LongRunRacePace, 24, PaceZone.Race);
        var easy = Run(8, SessionType.Easy, 8, PaceZone.Easy);
        var distance = Run(13, SessionType.LongRun, 22, PaceZone.LongRun);
        var race = Run(55, SessionType.Race, 42.195, PaceZone.Race);
        var plan = new PrivatePrescription(1, [past, easy, Run(10, SessionType.Easy, 10, PaceZone.Easy), distance, race],
            [new PrivatePace(PaceZone.Race, 320, 325)]);
        var week = new PersonalWeekReview(monday, PersonalVerdict.Progress, [], [], [],
            new PersonalSignals(40, 41, 4, 4, 100, 100, 1, 0, 0, 7, 355, 360),
            [new SessionOutcome(past.Id, today, "Long run", 24, 24, today, null, 40, 39)], CoachChange.None, null);
        var previous = week with { WeekStart = monday.AddDays(-7) };
        CoachChange? Suggest(PersonalWeekReview review) => MarathonProgression.Propose(plan, review, previous, today, blocked, goal);
        MarathonProgression.Propose(plan, week, null, today, blocked, goal).ShouldBeNull();
        Suggest(week with { Signals = week.Signals with { SleepHours = 4 } }).ShouldBeNull();
        Suggest(week with { Verdict = PersonalVerdict.Ease }).ShouldBeNull();
        var block = Suggest(week).ShouldNotBeNull();
        block.Kind.ShouldBe(CoachChangeKind.MarathonBlock);
        var revised = PrescriptionRevision.Apply(plan, block, today, blocked);
        var changed = revised.Sessions.Single(s => s.Id == distance.Id);
        changed.DistanceKm.ShouldBe(22);
        changed.Steps[1].Zone.ShouldBe(PaceZone.Race);
        changed.Steps[1].DistanceKm.ShouldBe(4);
        blocked.Add(distance.Date);
        Should.Throw<DomainException>(() => PrescriptionRevision.Apply(plan, block, today, blocked));
        var increase = Suggest(week).ShouldNotBeNull();
        increase.Kind.ShouldBe(CoachChangeKind.AddDistance);
        PrescriptionRevision.Apply(plan, increase, today, blocked).Sessions.Single(s => s.Id == easy.Id).DistanceKm.ShouldBe(9);
        var trial = new TimeTrialResult(10000, 2750, 45, 6050) { RaceKm = 42.195, PredictedRaceSeconds = 13000 };
        var faster = Suggest(week with { TimeTrial = trial }).ShouldNotBeNull();
        faster.Kind.ShouldBe(CoachChangeKind.MarathonGoal);
        faster.GoalSeconds.ShouldBe(13200);
        var goalReview = week with { TimeTrial = trial };
        var aim = TimeSpan.FromMinutes(225);
        var first = MarathonProgression.NextTarget(TimeSpan.FromMinutes(239), aim);
        first.ShouldBe(14040);
        var second = MarathonProgression.NextTarget(TimeSpan.FromSeconds(first), aim);
        second.ShouldBe(13740);
        var final = MarathonProgression.Propose(plan, goalReview, previous, today, blocked, TimeSpan.FromSeconds(second), aim);
        final.ShouldNotBeNull().GoalSeconds.ShouldBe(13499);
        MarathonProgression.Propose(plan, goalReview, previous, today, blocked, TimeSpan.FromSeconds(13499), aim).ShouldBeNull();
        MarathonProgression.NextTarget(goal, TimeSpan.FromHours(4)).ShouldBe((int)goal.TotalSeconds);
        var calibrated = GoalTraining.Change(plan, null, (int)goal.TotalSeconds, faster.GoalSeconds!.Value, today, blocked).Plan;
        calibrated.Paces.Single().FastestSecondsPerKm.ShouldBe(313);
        calibrated.Sessions[0].ShouldBe(past);
        Suggest(week with { TimeTrial = trial with { Metres = 5000 } }).ShouldBeNull();
    }
}
