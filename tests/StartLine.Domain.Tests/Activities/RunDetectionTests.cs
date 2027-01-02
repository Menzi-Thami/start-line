using StartLine.Domain.Activities;
using StartLine.Domain.Plans;

namespace StartLine.Domain.Tests.Activities;

/// <summary>Every run here is unmarked and unplanned: the type has to come from the recording and the runner's other runs.</summary>
public sealed class RunDetectionTests
{
    [Fact]
    public void Legacy_splits_can_label_a_run_but_never_produce_race_evidence()
    {
        static DetectedRun Legacy(RunBuilder builder)
        {
            var run = Record(builder);
            typeof(Activity).GetProperty(nameof(Activity.PaceBlocks))!.SetValue(run, null);
            return RunDetection.Of(run, Usual());
        }

        Legacy(new RunBuilder().Run(8000, 405)).Type.ShouldBe(DetectedRunType.Easy);
        Legacy(new RunBuilder().Run(18000, 405)).Type.ShouldBe(DetectedRunType.LongRun);
        var fast = Legacy(new RunBuilder().Run(5000, 300));
        fast.Type.ShouldBe(DetectedRunType.Tempo);
        fast.Effort.ShouldBeNull();
        Legacy(new RunBuilder().Run(3000, 300).Run(2000, 440)).Type.ShouldBe(DetectedRunType.Unclear);
        Legacy(new RunBuilder().Run(5000, 300).Stand(240)).Type.ShouldBe(DetectedRunType.Unclear);
    }

    [Fact]
    public void Uphill_work_requires_a_consented_max_and_a_direct_upload_and_does_not_predict_a_race()
    {
        static RunBuilder Hill() => new RunBuilder().Run(5000, 410, climbMetres: 160, heartRate: 172);
        var hill = Activity.Record(Guid.NewGuid(), Hill().Build(), Today, [], ActivityOrigin.Upload);
        RunDetection.Of(hill, Usual()).Type.ShouldBe(DetectedRunType.Easy);
        RunDetection.Of(Record(Hill()), Usual(), [], 190).Type.ShouldBe(DetectedRunType.Easy);
        var result = RunDetection.Of(hill, Usual(), [], 190);
        result.Type.ShouldBe(DetectedRunType.Tempo);
        result.Effort.ShouldBeNull();
        hill.ForgetHeartRate();
        RunDetection.Of(hill, Usual(), [], 190).Type.ShouldBe(DetectedRunType.Easy);
    }

    private static readonly DateOnly Today = new(2026, 12, 30);
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

    private static Activity Record(RunBuilder run, int daysAgo = 0) => Activity.Record(Guid.NewGuid(), run.Build(), Today.AddDays(-daysAgo), [],
        ActivityOrigin.Strava(Random.Shared.NextInt64(1, long.MaxValue), Now, false, false));

    /// <summary>A runner whose usual running is 8 km at 6:45/km, with one good 10 km effort (5:10/km) four weeks ago.</summary>
    private static List<Activity> Usual(double best = 310) =>
        [.. Enumerable.Range(1, 8).Select(i => Record(new RunBuilder().Run(8000, 400 + i), i * 4)), Record(new RunBuilder().Run(2000, 400).Run(10_000, best).Run(1000, 420), 28)];

    private static DetectedRun Detect(RunBuilder run, List<Activity>? others = null) => RunDetection.Of(Record(run), others ?? Usual());

    private static RunBuilder Reps(int count, double metres, double pace, double restMetres, double restPace)
    {
        var run = new RunBuilder().Run(2000, 400);
        for (var i = 0; i < count; i++) run = run.Run(metres, pace).Run(restMetres, restPace);
        return run.Run(1500, 410);
    }

    [Theory]
    [InlineData(8000, 420)]
    [InlineData(5000, 400)]
    [InlineData(10_000, 380)]
    public void Comfortable_running_is_easy_and_never_race_evidence(double metres, double pace)
    {
        var run = Detect(new RunBuilder().Run(metres, pace));
        run.Type.ShouldBe(DetectedRunType.Easy);
        run.Effort.ShouldBeNull();
    }

    [Theory]
    [InlineData(6, 1000, 280, 200, 480)]
    [InlineData(10, 400, 260, 200, 500)]
    [InlineData(4, 850, 282, 400, 470)] // Norwegian 4x4
    [InlineData(5, 1000, 280, 1, 90_000)] // standing recoveries
    public void Repetitions_with_recoveries_are_intervals_and_never_race_evidence(int count, double metres, double pace, double rest, double restPace)
    {
        var run = Detect(Reps(count, metres, pace, rest, restPace));
        run.Type.ShouldBe(DetectedRunType.Intervals);
        run.WorkParts.ShouldBe(count);
        run.WorkMetres.ShouldBeInRange(count * metres * 0.93, count * metres * 1.07);
        run.WorkPaceSecondsPerKm!.Value.ShouldBeInRange(pace - 8, pace + 12);
        run.Effort.ShouldBeNull();
    }

    [Fact]
    public void Repetitions_are_recognised_before_there_is_any_history() =>
        Detect(Reps(6, 1000, 280, 200, 480), []).Type.ShouldBe(DetectedRunType.Intervals);

    [Fact]
    public void One_long_hard_block_is_tempo()
    {
        var run = Detect(new RunBuilder().Run(2000, 400).Run(6000, 335).Run(2000, 410));
        run.Type.ShouldBe(DetectedRunType.Tempo);
        run.WorkParts.ShouldBe(1);
        run.WorkMetres.ShouldBeInRange(5800, 6200);
        run.Effort.ShouldBeNull("5:35/km is well short of the 5:10/km they've held for 10 km");
    }

    [Fact]
    public void Eight_kilometres_of_threshold_inside_twelve_is_tempo_and_not_race_evidence()
    {
        var run = Detect(new RunBuilder().Run(2000, 400).Run(8000, 335).Run(2000, 410));
        run.Type.ShouldBe(DetectedRunType.Tempo);
        run.WorkParts.ShouldBe(1);
        run.WorkMetres.ShouldBeInRange(7800, 8200);
        run.Effort.ShouldBeNull();
    }

    /// <summary>Every repetition here is near the runner's best (5:10/km for 10 km), so only the rests rule them out.</summary>
    [Theory]
    [InlineData(3, 3000, 305)]
    [InlineData(2, 5000, 305)]
    [InlineData(4, 2000, 300)]
    [InlineData(2, 8000, 315)] // marathon-pace blocks
    public void Long_repetitions_with_recoveries_are_tempo_work_and_never_race_evidence(int count, double metres, double pace)
    {
        var run = Detect(Reps(count, metres, pace, 600, 450));
        run.Type.ShouldBeOneOf(DetectedRunType.Tempo, DetectedRunType.LongRun);
        run.WorkParts.ShouldBe(count);
        run.Effort.ShouldBeNull();
    }

    [Fact]
    public void A_progression_run_is_not_race_evidence()
    {
        var run = new RunBuilder();
        foreach (var pace in new[] { 420, 405, 390, 375, 360, 345 }) run = run.Run(2000, pace);
        Detect(run).Effort.ShouldBeNull();
    }

    [Fact]
    public void A_fast_downhill_inside_a_run_is_not_race_evidence() =>
        Detect(new RunBuilder().Run(3000, 400).Run(5000, 285, climbMetres: -150).Run(2000, 400)).Effort.ShouldBeNull();

    [Fact]
    public void An_old_lifetime_best_does_not_hide_recent_fitness()
    {
        var history = Usual();
        history.Add(Record(new RunBuilder().Run(10_000, 250), daysAgo: 400));
        Detect(new RunBuilder().Run(5005, 290), history).Effort.ShouldNotBeNull();
    }

    /// <summary>Three short walks in a hard 5 km, unevenly spread, the way they come when it gets tough.</summary>
    private static RunBuilder WalkedIn(double pace = 285, int walkMetres = 50, double walkPace = 620) => new RunBuilder().Run(2000, 400)
        .Run(700, pace).Run(walkMetres, walkPace).Run(1900, pace).Run(walkMetres, walkPace).Run(1100, pace).Run(walkMetres, walkPace).Run(1150, pace).Run(1000, 430);

    [Fact]
    public void Short_walks_in_a_hard_five_kilometres_do_not_make_it_intervals()
    {
        var run = Record(WalkedIn());
        run.PaceBlocks!.Count(b => b.Faster).ShouldBeGreaterThan(2);

        var detected = RunDetection.Of(run, Usual());
        detected.Type.ShouldNotBe(DetectedRunType.Intervals);
        (detected.WorkParts, detected.Fits(SessionType.Tempo)).ShouldBe((1, true));
        detected.WorkMetres.ShouldBeInRange(4800, 5200);
        // The walks cost time, and its pace says so. It isn't race evidence: that takes a stretch without a break.
        detected.WorkPaceSecondsPerKm!.Value.ShouldBeGreaterThan(286);
        detected.Effort.ShouldBeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Short_stops_in_it_do_not_either(bool paused)
    {
        RunBuilder Stop(RunBuilder run) => paused ? run.Pause(30) : run.Stand(30);
        var run = Stop(Stop(Stop(new RunBuilder().Run(2000, 400).Run(700, 285)).Run(1900, 285)).Run(1100, 285)).Run(1150, 285).Run(1000, 430);
        var detected = Detect(run);
        (detected.Type, detected.WorkParts, detected.Effort).ShouldBe((DetectedRunType.Tempo, 1, null));
    }

    [Fact]
    public void A_stride_after_a_hard_five_kilometres_leaves_its_result_alone()
    {
        var effort = Detect(new RunBuilder().Run(2000, 400).Run(5000, 285).Stand(30).Run(200, 260).Run(1500, 430)).Effort.ShouldNotBeNull();
        (effort.DistanceMetres, Math.Round(effort.Elapsed.TotalSeconds)).ShouldBe((5000, 1425));
    }

    [Theory]
    [InlineData(6, 1000, 280, 60, 600)] // a short rest between even repeats is still a rest
    [InlineData(8, 600, 270, 50, 700)]
    public void Even_repeats_stay_intervals_however_short_the_rest(int count, double metres, double pace, double rest, double restPace)
    {
        var run = Detect(Reps(count, metres, pace, rest, restPace));
        run.Type.ShouldBe(DetectedRunType.Intervals);
        run.Effort.ShouldBeNull();
    }

    [Fact]
    public void Repeats_of_different_lengths_with_real_recoveries_stay_intervals()
    {
        var run = Detect(Set([400, 800, 1200, 800, 400], restMetres: 200));
        run.Type.ShouldBe(DetectedRunType.Intervals);
        run.Effort.ShouldBeNull();
    }

    private static RunBuilder Set(int[] lengths, double restMetres, double restPace = 480)
    {
        var run = new RunBuilder().Run(2000, 400);
        foreach (var metres in lengths) run = run.Run(metres, 285).Run(restMetres, restPace);
        return run.Run(1500, 410);
    }

    [Theory]
    [InlineData(1600, 1200, 800, 1200, 1600)]
    [InlineData(1000, 2000, 3000, 2000, 1000)]
    [InlineData(2000, 2000, 1000, 1000)]
    [InlineData(5000, 400, 400)]
    public void Ladders_and_mixed_sets_keep_their_repetitions_on_a_short_rest(params int[] lengths)
    {
        var run = Detect(Set(lengths, restMetres: 50, restPace: 660));
        run.WorkParts.ShouldBeGreaterThan(1);
        run.Effort.ShouldBeNull();
    }

    [Theory]
    [InlineData(30)]
    [InlineData(35)]
    [InlineData(40)]
    public void Repeats_found_next_to_a_brief_rest_are_matched_across_the_whole_run(int rest)
    {
        // The short ones at the ends have too long a rest beside them to be joined, but they still show what the session was.
        Detect(Set([400, 800, 1200, 800, 400], restMetres: rest / 0.48, restPace: 480)).Type.ShouldBe(DetectedRunType.Intervals);
    }

    [Fact]
    public void A_walk_near_the_end_does_not_take_race_evidence_away()
    {
        const double pace = 346;
        List<Activity> usual = [.. Enumerable.Range(1, 6).Select(i => Record(new RunBuilder().Run(8000, 400), i * 4))];
        Detect(new RunBuilder().Run(1760, 410).Run(9500, pace).Run(70, 430).Run(1000, pace).Run(740, 420), usual).Effort.ShouldNotBeNull();
    }

    [Theory]
    [InlineData(1680, 1260, 840, 420)]
    [InlineData(2000, 1600, 1200)]
    [InlineData(1000, 1000, 1000, 1000, 1000, 1000)]
    public void No_rest_between_repeats_is_short_enough_to_make_them_race_evidence(params int[] lengths)
    {
        for (var rest = 25; rest <= 60; rest += 5) Detect(Set(lengths, restMetres: rest / 0.48, restPace: 480)).Effort.ShouldBeNull($"{rest} s");
    }

    [Fact]
    public void A_few_long_blocks_are_tempo_not_intervals()
    {
        var run = Detect(Reps(3, 2000, 320, 300, 480));
        run.Type.ShouldBe(DetectedRunType.Tempo);
        run.WorkParts.ShouldBe(3);
    }

    [Theory]
    [InlineData(5005, 290)]
    [InlineData(10_000, 305)]
    public void An_all_out_run_is_recognised_without_being_marked(double metres, double pace)
    {
        var run = Detect(new RunBuilder().Run(metres, pace));
        run.Type.ShouldBe(DetectedRunType.TimeTrial);
        run.Effort.ShouldNotBeNull().Elapsed.TotalSeconds.ShouldBeInRange(metres / 1000 * pace * 0.98, metres / 1000 * pace * 1.02);
    }

    [Fact]
    public void A_time_trial_with_a_warm_up_in_the_same_recording_still_counts()
    {
        var run = Detect(new RunBuilder().Run(2000, 400).Run(5000, 285).Run(1000, 430));
        var effort = run.Effort.ShouldNotBeNull();
        effort.DistanceMetres.ShouldBe(5000);
        effort.Elapsed.TotalSeconds.ShouldBeInRange(1420, 1430);
    }

    [Fact]
    public void A_fast_ten_kilometres_inside_a_longer_run_is_an_effort()
    {
        var run = Detect(new RunBuilder().Run(4000, 400).Run(10_000, 305).Run(4000, 400));
        run.Type.ShouldBe(DetectedRunType.LongRun);
        run.WorkMetres.ShouldBeInRange(9800, 10_200);
        run.Effort.ShouldNotBeNull().DistanceMetres.ShouldBe(10_000);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(430)]
    public void A_long_easy_run_is_a_long_run_and_not_race_evidence(double pace)
    {
        var run = Detect(new RunBuilder().Run(20_000, pace));
        run.Type.ShouldBe(DetectedRunType.LongRun);
        run.Effort.ShouldBeNull();
    }

    [Fact]
    public void A_strong_finish_keeps_a_long_run_a_long_run_and_says_how_much_was_faster()
    {
        var run = Detect(new RunBuilder().Run(16_000, 420).Run(8000, 338));
        run.Type.ShouldBe(DetectedRunType.LongRun);
        run.WorkParts.ShouldBe(1);
        run.WorkMetres.ShouldBeInRange(7800, 8200);
    }

    [Fact]
    public void A_fade_after_a_long_effort_counts_against_it()
    {
        var run = Detect(new RunBuilder().Run(33_000, 320).Run(9195, 480), Usual(best: 340));
        run.Effort.ShouldNotBeNull().DistanceMetres.ShouldBe(42_195, 60);
    }

    [Fact]
    public void Slightly_quicker_than_usual_is_steady() =>
        Detect(new RunBuilder().Run(8000, 365)).Type.ShouldBe(DetectedRunType.Steady);

    [Fact]
    public void Strides_and_traffic_lights_leave_an_easy_run_easy()
    {
        var strides = new RunBuilder().Run(6000, 405);
        for (var i = 0; i < 5; i++) strides = strides.Run(100, 230).Run(150, 480);
        Detect(strides).Type.ShouldBe(DetectedRunType.Easy);
        Detect(new RunBuilder().Run(3000, 400).Stand(60).Run(3000, 400).Stand(40).Run(2000, 400)).Type.ShouldBe(DetectedRunType.Easy);
    }

    [Fact]
    public void Rolling_hills_are_not_intervals_and_a_downhill_is_not_an_effort()
    {
        var rolling = new RunBuilder();
        for (var i = 0; i < 5; i++) rolling = rolling.Run(800, 450, climbMetres: 30).Run(800, 350, climbMetres: -30);
        Detect(rolling).Type.ShouldBe(DetectedRunType.Easy);
        Detect(new RunBuilder().Run(5000, 280, climbMetres: -150)).Effort.ShouldBeNull();
    }

    [Fact]
    public void A_shaky_gps_does_not_turn_an_easy_run_into_a_workout()
    {
        var random = new Random(7);
        var run = new RunBuilder();
        for (var i = 0; i < 160; i++) run = run.Run(50, 405 + (random.NextDouble() - 0.5) * 110);
        Detect(run).Type.ShouldBe(DetectedRunType.Easy);
    }

    [Fact]
    public void A_treadmill_run_has_a_type_but_is_not_race_evidence() =>
        Detect(new RunBuilder().Kind(ActivityKind.TreadmillRun).Run(5000, 285)).Effort.ShouldBeNull();

    [Fact]
    public void Without_enough_other_runs_it_says_so_instead_of_guessing()
    {
        Detect(new RunBuilder().Run(5000, 285), Usual()[..2]).ShouldBe(DetectedRun.Unclear);
        Detect(new RunBuilder().Run(8000, 420), []).ShouldBe(DetectedRun.Unclear);
    }

    [Fact]
    public void Someone_who_only_runs_easily_gets_no_race_evidence_from_their_quickest_easy_run()
    {
        List<Activity> easy = [.. Enumerable.Range(1, 8).Select(i => Record(new RunBuilder().Run(8000, 400 + i * 4), i))];
        Detect(new RunBuilder().Run(8000, 392), easy).Effort.ShouldBeNull();
    }

    [Fact]
    public void Fast_is_fast_for_the_runner()
    {
        List<Activity> quick = [.. Enumerable.Range(1, 8).Select(i => Record(new RunBuilder().Run(12_000, 285), i))];
        Detect(new RunBuilder().Run(10_000, 290), quick).Type.ShouldBe(DetectedRunType.Easy);
        List<Activity> slow = [.. Enumerable.Range(1, 8).Select(i => Record(new RunBuilder().Run(5000, 540), i))];
        Detect(new RunBuilder().Run(5000, 440), slow).Type.ShouldBe(DetectedRunType.TimeTrial);
    }

    [Theory]
    [InlineData(DetectedRunType.Tempo, SessionType.Easy, false)]
    [InlineData(DetectedRunType.Intervals, SessionType.LongRun, false)]
    [InlineData(DetectedRunType.Easy, SessionType.Intervals, false)]
    [InlineData(DetectedRunType.Easy, SessionType.Hills, true)]
    [InlineData(DetectedRunType.Unclear, SessionType.Tempo, true)]
    [InlineData(DetectedRunType.Tempo, SessionType.CruiseIntervals, true)]
    [InlineData(DetectedRunType.LongRun, SessionType.LongRunRacePace, true)]
    public void The_recording_wins_only_when_it_can_tell(DetectedRunType detected, SessionType planned, bool fits) =>
        new DetectedRun(detected).Fits(planned).ShouldBe(fits);
}
