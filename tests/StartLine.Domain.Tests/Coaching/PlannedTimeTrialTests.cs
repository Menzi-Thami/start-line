using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;
using StartLine.Domain.Tests.Activities;

namespace StartLine.Domain.Tests.Coaching;

public sealed class PlannedTimeTrialTests
{
    private static readonly DateOnly Today = new(2026, 10, 18);
    private static readonly DateTimeOffset Now = new(2026, 10, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly PlannedTimeTrial Trial = new(Today.AddDays(-1), Today.AddDays(-1), 5, 400, 330, new HashSet<DateOnly> { Today });

    private static Activity Run(RunBuilder run, int daysAgo = 1) => Activity.Record(Guid.NewGuid(), run.Build(), Today.AddDays(-daysAgo), [], ActivityOrigin.Upload);
    private static RunBuilder WarmedUp(double pace = 300, double metres = 5000) => new RunBuilder().Run(1500, 420).Run(metres, pace).Run(1000, 420);

    private static SessionCheckIn Answer(int daysAgo = 1, int? effort = null, CheckInStatus status = CheckInStatus.Done, bool ill = false, double? km = null, double? minutes = null) =>
        SessionCheckIn.Create(Guid.NewGuid(), Today.AddDays(-daysAgo), SessionType.Tempo,
            new(status, effort, PainLevel.None, null, Ill: ill, DistanceKm: km, Duration: minutes is { } m ? TimeSpan.FromMinutes(m) : null));

    private static PrivateObservedEvidence Assess(Activity[] runs, SessionCheckIn[]? answers = null, PrivateRecordingFeedback[]? feedback = null, PlannedTimeTrial? trial = null) =>
        PrivateObservedTraining.Assess(42.195, Today, Now, runs, answers ?? [], feedback ?? [], [], trials: [trial ?? Trial]);

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(10)]
    public void Its_time_counts_whatever_the_runner_rated_it(int? effort)
    {
        var run = Run(WarmedUp());
        var observed = Assess([run], [Answer(effort: effort)]);
        var result = observed.Results.ShouldHaveSingleItem();
        (result.Id, result.DistanceKm, result.Trial, result.Hurt, result.Effort).ShouldBe((run.Id, 5, true, false, null));
        result.ElapsedSeconds.ShouldBeInRange(1499, 1501);
        observed.LatestTrial!.Result.ShouldBe(result);
        PrivateTrainingOutlook.AssessObservations(42.195, 14400, Today, observed.Results).Status.ShouldBe("Estimate");
        // Rating it hard is what a time trial is for, so it doesn't ask for less training.
        observed.Training.Advice.ShouldBe("KeepSteady");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void A_slow_trial_is_a_result_not_a_missed_pace(bool planned, bool missed)
    {
        static SessionStep Part(double km, double pace) => new(StepKind.Run, DistanceKm: km,
            Pace: new(Pace.FromSecondsPerKilometre(pace), Pace.FromSecondsPerKilometre(pace + 10)));
        var session = new PlannedSessionMatch("Plan", SessionType.Tempo, "5 km time trial", 7.5, null, null, Shape: WorkShape.ByEffort,
            EasyFastestPaceSecondsPerKm: 410, EasySlowestPaceSecondsPerKm: 420)
        { Steps = [Part(1.5, 410), Part(5, 270), Part(1, 410)] };
        Activity Slow(int daysAgo) => Activity.Record(Guid.NewGuid(), WarmedUp(320).Build(), Today.AddDays(-daysAgo), [session], ActivityOrigin.Upload);

        IReadOnlyList<PlannedTimeTrial> trials = planned ? [Trial, Trial with { PlannedOn = Today.AddDays(-8), Date = Today.AddDays(-8) }] : [];
        var training = PrivateObservedTraining.Assess(42.195, Today, Now, [Slow(1), Slow(8)], [], [], [], trials: trials).Training with
        { CompleteWeeks = 4, TypicalWeeklyKm = 50, LongestRunKm = 28 };
        var slowerThanTheGoal = new PrivateTrainingOutlook("Estimate", GoalVerdict.AtRisk, 13200, 14000, 15500, 14800, "Moderate", 2, Today, "", []);
        PrivateObservedTraining.WithContext(slowerThanTheGoal, training, 42.195).ReviewSlowerGoal.ShouldBe(missed);
    }

    [Theory]
    [InlineData(300, 0)] // a pick-up and a wait on the start line
    [InlineData(0, 500)] // a short fast bit after it
    public void A_distance_without_a_kept_result_is_not_mixed_up_with_what_was_run_next_to_it(double before, double after)
    {
        var builder = new RunBuilder().Run(2000, 420);
        if (before > 0) builder = builder.Run(before, 290).Stand(30);
        builder = builder.Run(8000, 300);
        if (after > 0) builder = builder.Run(50, 600).Run(after, 300);
        Assess([Run(builder.Run(1200, 430))], trial: Trial with { Km = 8 }).Results.ShouldHaveSingleItem().ElapsedSeconds.ShouldBeInRange(2390, 2410);
    }

    [Fact]
    public void Stopping_the_run_does_not_stop_the_clock()
    {
        var run = Run(new RunBuilder().Run(1500, 420).Run(2500, 300).Stand(60).Run(2500, 300).Run(1000, 420));
        Assess([run]).Results.ShouldHaveSingleItem().ElapsedSeconds.ShouldBeInRange(1555, 1561);
    }

    [Fact]
    public void A_short_run_an_easy_run_and_one_the_runner_took_back_do_not_count()
    {
        Assess([Run(new RunBuilder().Run(4800, 300))]).LatestTrial.ShouldBeNull();
        Assess([Run(new RunBuilder().Run(9000, 420))]).LatestTrial.ShouldBeNull();
        var run = Run(WarmedUp());
        Assess([run], feedback: [new(run.Id, false, null)]).Results.ShouldBeEmpty();
        Assess([run], [Answer(effort: 3, status: CheckInStatus.SwappedForEasy)]).Results.ShouldBeEmpty();
        Assess([run], [Answer(effort: 9, status: CheckInStatus.CutShort)]).Results.ShouldBeEmpty();
    }

    [Fact]
    public void A_watch_that_reads_a_few_metres_short_still_covers_the_distance()
    {
        var result = Assess([Run(new RunBuilder().Run(4970, 300))]).Results.ShouldHaveSingleItem();
        result.DistanceKm.ShouldBe(5);
        result.ElapsedSeconds.ShouldBeInRange(1498, 1502);
    }

    [Fact]
    public void Illness_that_day_keeps_the_time_and_holds_faster_paces()
    {
        var read = Assess([Run(WarmedUp())], [Answer(ill: true)]).LatestTrial!;
        read.Result.Hurt.ShouldBeTrue();
        TimeTrialRead.Of(read, 42.195, 14400, Today).FasterPacesHeld.ShouldBeTrue();
    }

    [Fact]
    public void Run_a_day_or_two_away_it_is_found_unless_that_day_had_its_own_hard_session_or_it_was_done_on_its_day()
    {
        var planned = Trial with { PlannedOn = Today.AddDays(-3), Date = Today.AddDays(-3) };
        var found = Assess([Run(WarmedUp(), daysAgo: 2)], trial: planned).LatestTrial!;
        (found.PlannedOn, found.Result.Date).ShouldBe((Today.AddDays(-3), Today.AddDays(-2)));
        Assess([Run(WarmedUp(), daysAgo: 0)], trial: planned with { Date = Today.AddDays(-2) }).LatestTrial.ShouldBeNull();
        Assess([Run(WarmedUp(350), daysAgo: 2)], trial: planned).LatestTrial.ShouldBeNull();
        Assess([Run(WarmedUp(), daysAgo: 2)], [Answer(daysAgo: 3)], trial: planned).LatestTrial.ShouldBeNull();
        Assess([Run(WarmedUp(), daysAgo: 6)], trial: planned).LatestTrial.ShouldBeNull();
    }

    [Fact]
    public void A_time_typed_in_for_the_trial_itself_counts_and_one_with_a_warm_up_in_it_does_not()
    {
        var result = Assess([], [Answer(effort: 6, km: 5, minutes: 25)]).Results.ShouldHaveSingleItem();
        (result.ElapsedSeconds, result.Trial).ShouldBe((1500, true));
        Assess([], [Answer(effort: 6, km: 8, minutes: 45)]).Results.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(1.0, TimeTrialReach.WithinReach)]
    [InlineData(0.97, TimeTrialReach.Stretch)]
    [InlineData(0.9, TimeTrialReach.Beyond)]
    public void The_result_says_whether_the_target_is_within_reach(double share, TimeTrialReach reach)
    {
        var trial = Assess([Run(WarmedUp())]).LatestTrial!;
        var estimate = TimeTrialRead.Of(trial, 42.195, 14400, Today).EstimatedRaceSeconds!.Value;
        TimeTrialRead.Of(trial, 42.195, (int)Math.Ceiling(estimate * share), Today).Reach.ShouldBe(reach);
    }

    [Fact]
    public void The_plan_says_when_and_how_far_and_follows_a_run_done_on_another_day()
    {
        var planned = Today.AddDays(-3);
        PrivateStep Step(double km, PaceZone zone, double pace) => new(StepKind.Run, km, null, zone, pace, pace + 10, null, 1, []);
        var session = new PrivateSession(Guid.NewGuid(), planned, SessionType.Tempo, "5 km time trial", 9, PaceZone.Race, [Step(2, PaceZone.Easy, 400), Step(5, PaceZone.Race, 290)]);
        var saved = SavedPlan.CreatePrivate(Guid.NewGuid(), "Marathon", new SavedPlanInputs(null, "Marathon", 42.195, Today.AddDays(60), TimeSpan.FromHours(4),
            [DayOfWeek.Sunday], DayOfWeek.Sunday, 45, default, [], Today.AddDays(-30)), new(1, [session], [new(PaceZone.Easy, 400, 430), new(PaceZone.Tempo, 320, 330)]));
        var found = PlannedTimeTrial.Of(saved, Today.AddDays(-42), Today).ShouldHaveSingleItem();
        (found.PlannedOn, found.Date, found.Km, found.EasyPace, found.TempoPace).ShouldBe((planned, planned, 5, 400, 330));
        saved.PutOnDayRun(new RunOnAnotherDay(planned, planned, planned.AddDays(1), session.ToPlanned()));
        PlannedTimeTrial.Of(saved, Today.AddDays(-42), Today).Single().Date.ShouldBe(planned.AddDays(1));
    }

    [Fact]
    public void What_the_runner_said_on_the_plan_it_came_from_still_counts()
    {
        var run = Run(WarmedUp());
        Assess([run], trial: Trial with { CheckIns = [Answer(ill: true)] }).LatestTrial!.Result.Hurt.ShouldBeTrue();
        Assess([run], trial: Trial with { CheckIns = [Answer(effort: 3, status: CheckInStatus.SwappedForEasy)] }).LatestTrial.ShouldBeNull();
        Assess([run], trial: Trial with { Feedback = [new(run.Id, false, null)] }).LatestTrial.ShouldBeNull();
        Assess([], trial: Trial with { CheckIns = [Answer(effort: 9, km: 5, minutes: 25)] }).LatestTrial!.Result.ElapsedSeconds.ShouldBe(1500);
    }

    [Theory]
    [InlineData(8, 8000, 2400)]
    [InlineData(12, 12000, 3600)]
    [InlineData(16.1, 16100, 4830)]
    public void Any_distance_is_measured_inside_a_run_with_a_warm_up(double km, double metres, int seconds)
    {
        var run = Run(new RunBuilder().Run(2000, 420).Run(metres, 300).Run(1500, 420));
        var result = Assess([run], trial: Trial with { Km = km }).Results.ShouldHaveSingleItem();
        result.DistanceKm.ShouldBe(km);
        ((double)result.ElapsedSeconds).ShouldBeInRange(seconds * 0.99, seconds * 1.02);
        // Kept distances answer with the quickest stretch, which part of a run can be. The others need the whole stretch.
        if (km < 16) Assess([Run(new RunBuilder().Run(2000, 420).Run(metres * 0.6, 300).Run(metres * 0.6, 420))], trial: Trial with { Km = km }).LatestTrial.ShouldBeNull();
    }
}
