using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Activities;

public sealed class RunRatingTests
{
    private const int MaxHeartRate = 196;
    private static readonly PaceRange Easy = new(Pace.FromSecondsPerKilometre(400), Pace.FromSecondsPerKilometre(460));
    private static readonly PaceRange Work = new(Pace.FromSecondsPerKilometre(290), Pace.FromSecondsPerKilometre(310));

    private static SessionStep Run(double km, PaceRange pace, PaceZone zone = PaceZone.Easy) => new(StepKind.Run, DistanceKm: km, Zone: zone, Pace: pace);

    private static PlannedSessionMatch Planned(SessionType type, double km, params SessionStep[] steps) =>
        new("Synthetic plan", type, type.ToString(), km, 400, 460, EasyFastestPaceSecondsPerKm: 400, EasySlowestPaceSecondsPerKm: 460) { Steps = steps };

    private static RunRating Rate(Activity run, int? max = MaxHeartRate, bool useHeartRate = true) =>
        RunRating.Rate(run, SessionAssessment.Assess(run), max, useHeartRate);

    private static RunCheckResult? Result(RunRating rating, RunCheckKind kind) => rating.Checks.SingleOrDefault(c => c.Kind == kind)?.Result;

    [Fact]
    public void An_easy_run_slower_than_its_range_with_a_low_heart_rate_is_nailed()
    {
        var rating = Rate(new RunBuilder().Run(4000, 551, heartRate: 132).Record(Planned(SessionType.Recovery, 4, Run(4, Easy))));

        rating.Level.ShouldBe(RunRatingLevel.NailedIt);
        rating.Checks.Select(c => c.Kind).ShouldBe([RunCheckKind.Distance, RunCheckKind.Pace, RunCheckKind.HeartRate]);
        rating.Checks.Single(c => c.Kind == RunCheckKind.HeartRate).To.ShouldBe(150);
    }

    [Theory]
    [InlineData(430, 165, RunRatingLevel.GoodRun, RunCheckResult.Good, RunCheckResult.Watch)]
    [InlineData(330, 140, RunRatingLevel.GoodRun, RunCheckResult.Watch, RunCheckResult.Good)]
    [InlineData(330, 170, RunRatingLevel.OffPlan, RunCheckResult.Watch, RunCheckResult.Watch)]
    public void An_easy_run_that_was_not_easy_says_whether_pace_or_heart_rate_gave_it_away(
        double pace, int heartRate, RunRatingLevel level, RunCheckResult paceResult, RunCheckResult heartResult)
    {
        var rating = Rate(new RunBuilder().Run(5000, pace, heartRate: heartRate).Record(Planned(SessionType.Easy, 5, Run(5, Easy))));

        rating.Level.ShouldBe(level);
        Result(rating, RunCheckKind.Pace).ShouldBe(paceResult);
        Result(rating, RunCheckKind.HeartRate).ShouldBe(heartResult);
    }

    [Fact]
    public void Heart_rate_is_left_out_without_a_max_or_consent_never_failed()
    {
        var run = new RunBuilder().Run(5000, 430, heartRate: 185).Record(Planned(SessionType.LongRun, 5, Run(5, Easy)));

        foreach (var rating in new[] { Rate(run, max: null), Rate(run, useHeartRate: false) })
        {
            rating.Level.ShouldBe(RunRatingLevel.NailedIt);
            Result(rating, RunCheckKind.HeartRate).ShouldBeNull();
        }

        Rate(run, useHeartRate: false).Checks.ShouldNotContain(c => c.Kind == RunCheckKind.Steadiness);
    }

    [Fact]
    public void A_long_run_whose_heart_rate_climbs_for_the_same_pace_is_one_to_watch()
    {
        var rating = Rate(new RunBuilder().Run(6000, 430, heartRate: 135).Run(6000, 430, heartRate: 150).Record(Planned(SessionType.LongRun, 12, Run(12, Easy))));

        rating.Level.ShouldBe(RunRatingLevel.GoodRun);
        Result(rating, RunCheckKind.Steadiness).ShouldBe(RunCheckResult.Watch);
        rating.Checks.Single(c => c.Kind == RunCheckKind.HeartRate).To.ShouldBe(155);
    }

    [Theory]
    [InlineData(3, RunRatingLevel.OffPlan)]
    [InlineData(4.5, RunRatingLevel.GoodRun)]
    [InlineData(5, RunRatingLevel.NailedIt)]
    [InlineData(7, RunRatingLevel.GoodRun)]
    public void Distance_counts_and_far_short_is_not_the_session_however_easy(double ranKm, RunRatingLevel expected) =>
        Rate(new RunBuilder().Run(ranKm * 1000, 430, heartRate: 135).Record(Planned(SessionType.Easy, 5, Run(5, Easy)))).Level.ShouldBe(expected);

    [Theory]
    [InlineData(300, 300, RunRatingLevel.NailedIt, 2)]
    [InlineData(300, 350, RunRatingLevel.GoodRun, 1)]
    public void Reps_are_counted_and_a_hard_session_is_not_held_to_an_easy_heart_rate(double first, double second, RunRatingLevel expected, int good)
    {
        var reps = new SessionStep(StepKind.Repeat, Times: 2, Block: new SessionSteps([
            Run(1, Work, PaceZone.Interval), new(StepKind.Recover, Duration: TimeSpan.FromSeconds(60), Pace: Easy)]));
        var run = new RunBuilder().Run(1000, first, heartRate: 182).Run(100, 600).Run(1000, second, heartRate: 185).Run(100, 600)
            .Record(Planned(SessionType.Intervals, 2.2, reps) with { WorkZone = PaceZone.Interval, Shape = WorkShape.Reps });

        var rating = Rate(run);
        rating.Level.ShouldBe(expected);
        var pace = rating.Checks.Single(c => c.Kind == RunCheckKind.Pace);
        (pace.Parts, pace.PartsGood).ShouldBe((2, good));
        Result(rating, RunCheckKind.HeartRate).ShouldBeNull();
    }

    [Theory]
    [InlineData("5 km time trial", RunCheckResult.Good)]
    [InlineData("Tempo", RunCheckResult.Watch)]
    public void Beating_the_target_is_the_point_of_a_time_trial_only(string title, RunCheckResult expected)
    {
        var run = new RunBuilder().Run(5000, 260, heartRate: 180)
            .Record(Planned(SessionType.Tempo, 5, Run(5, Work, PaceZone.Race)) with { Title = title, WorkZone = PaceZone.Race });

        Result(Rate(run), RunCheckKind.Pace).ShouldBe(expected);
    }

    private static PlannedSessionMatch Trial(string title = "5 km time trial") => Planned(SessionType.Tempo, 8,
        Run(2, Easy), Run(5, Work, PaceZone.Race), Run(1, Easy)) with
    { Title = title, Shape = WorkShape.ByEffort };

    [Theory]
    [InlineData(300, RunRatingLevel.NailedIt)]
    [InlineData(262, RunRatingLevel.NailedIt)]
    [InlineData(340, RunRatingLevel.GoodRun)]
    public void A_time_trial_is_judged_on_its_distance_wherever_it_was_run(double pace, RunRatingLevel expected)
    {
        // A longer warm-up than planned, and the watch paused before the start and after the finish.
        var run = new RunBuilder().Run(2600, 420).Pause(200).Run(5000, pace, heartRate: 182).Pause(60).Run(900, 430).Record(Trial());

        var trial = run.MeasuredWorkout().ShouldNotBeNull().Stages[1];
        (trial.RecordedMetres, trial.Coverage).ShouldBe((5000, 1));
        trial.PaceSecondsPerKm!.Value.ShouldBe(pace, 1);
        var assessment = SessionAssessment.Assess(run);
        assessment.ObservedPaceSecondsPerKm!.Value.ShouldBe(pace, 1);
        assessment.Stages.Select(s => s.Purpose).ShouldBe([StagePurpose.WarmUp, StagePurpose.Work, StagePurpose.CoolDown]);
        var rating = Rate(run);
        rating.Level.ShouldBe(expected);
        rating.Checks.Single(c => c.Kind == RunCheckKind.Pace).Parts.ShouldBe(1);
    }

    [Fact]
    public void An_easy_warm_up_is_never_taken_for_the_trial()
    {
        var builder = new RunBuilder().Run(1600, 420).Run(5000, 300).Run(900, 430);
        SessionStep[] unfound = [new(StepKind.Run, Duration: TimeSpan.FromMinutes(20), Pace: Work), new(StepKind.Run, DistanceKm: 5, Zone: PaceZone.Race)];
        foreach (var trial in unfound)
        {
            var run = builder.Record(Planned(SessionType.Tempo, 7, Run(1, Easy), trial, Run(1, Easy)) with { Title = "Time trial", Shape = WorkShape.ByEffort });
            run.MeasuredWorkout().ShouldBe(run.WorkoutExecution);
        }
    }

    [Fact]
    public void A_time_trial_inside_a_long_run_can_still_go_to_plan()
    {
        var run = new RunBuilder().Run(8500, 430).Run(10_000, 300).Run(1500, 430)
            .Record(Planned(SessionType.LongRunRacePace, 20, Run(8, Easy), Run(10, Work, PaceZone.Race), Run(2, Easy)) with { Title = "Long run with 10 km time trial" });
        SessionAssessment.Assess(run).Execution.ShouldBe(SessionExecution.WithinGuide);
    }

    [Fact]
    public void Walking_in_a_time_trial_counts_against_its_time()
    {
        var run = new RunBuilder().Run(2000, 420).Run(2000, 300).Run(50, 600).Run(2950, 300).Run(1000, 430).Record(Trial());
        SessionAssessment.Assess(run).ObservedPaceSecondsPerKm!.Value.ShouldBe((4950 * 0.3 + 30) / 5, 1);
    }

    [Fact]
    public void Only_a_planned_time_trial_that_was_raced_is_timed_that_way()
    {
        // An ordinary tempo keeps its planned windows.
        var builder = new RunBuilder().Run(2600, 420).Run(5000, 300).Run(900, 430);
        var tempo = builder.Record(Trial("Tempo"));
        tempo.MeasuredWorkout().ShouldBe(tempo.WorkoutExecution);
        // Jogged round on the day: nothing was raced, so there's no trial to time.
        var jogged = new RunBuilder().Run(8000, 430).Record(Trial());
        jogged.MeasuredWorkout().ShouldBe(jogged.WorkoutExecution);
        // A treadmill's distance is a guess.
        var treadmill = new RunBuilder().Kind(ActivityKind.TreadmillRun).Run(2600, 420).Run(5000, 300).Run(900, 430).Record(Trial());
        treadmill.MeasuredWorkout().ShouldBe(treadmill.WorkoutExecution);
    }

    [Fact]
    public void Extra_runs_races_hills_and_ambiguous_days_are_not_rated()
    {
        Rate(new RunBuilder().Run(5000, 430).Record([])).Level.ShouldBe(RunRatingLevel.NotRated);
        Rate(new RunBuilder().Run(5000, 300).Record(Planned(SessionType.Race, 5, Run(5, Work, PaceZone.Race)))).Level.ShouldBe(RunRatingLevel.NotRated);
        Rate(new RunBuilder().Run(5000, 300).Record(Planned(SessionType.Hills, 5, Run(5, Work, PaceZone.Interval)))).Level.ShouldBe(RunRatingLevel.NotRated);

        var easy = new RunBuilder().Run(5000, 430).Record(Planned(SessionType.Easy, 5, Run(5, Easy)));
        RunRating.Rate(easy, SessionAssessment.Assess(easy, allowWindows: false), MaxHeartRate).ShouldBeEquivalentTo(new RunRating(RunRatingLevel.NotRated, []));
    }

    [Fact]
    public void The_coach_and_the_rating_share_one_easy_heart_rate_limit() =>
        PersonalCoachLimits.FromMaxHeartRate(MaxHeartRate).ShouldBe(new PersonalCoachLimits(150, 155));
}
