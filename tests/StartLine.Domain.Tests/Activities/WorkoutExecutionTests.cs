using StartLine.Domain.Activities;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Activities;

public sealed class WorkoutExecutionTests
{
    private static readonly PaceRange Target = new(Pace.FromSecondsPerKilometre(290), Pace.FromSecondsPerKilometre(310));

    private static List<ActivitySample> Stream(params (int Seconds, double Pace)[] blocks)
    {
        var samples = new List<ActivitySample> { new(TimeSpan.Zero, 0) };
        var seconds = 0;
        var metres = 0d;
        foreach (var block in blocks)
        {
            for (var i = 0; i < block.Seconds; i++)
            {
                seconds++;
                metres += block.Pace > 0 ? 1000 / block.Pace : 0;
                samples.Add(new ActivitySample(TimeSpan.FromSeconds(seconds), metres));
            }
        }

        return samples;
    }

    [Fact]
    public void Full_distance_does_not_turn_badly_paced_repeats_into_successful_intervals()
    {
        var steps = new[] { new SessionStep(StepKind.WarmUp, DistanceKm: 1),
            new SessionStep(StepKind.Repeat, Times: 2, Block: new SessionSteps([
                new(StepKind.Run, DistanceKm: 1, Pace: Target), new(StepKind.Recover, Duration: TimeSpan.FromSeconds(60))])),
            new SessionStep(StepKind.CoolDown, DistanceKm: 1) };
        var result = WorkoutExecution.Assess(Stream((300, 300), (600, 600), (60, 600), (600, 600), (60, 600), (300, 300)), steps)!;
        result.Stages.Count.ShouldBe(6);
        result.Stages[1].Coverage.ShouldBe(1, .001);
        result.Stages[1].InTargetShare.ShouldBe(0);
        result.Stages[3].InTargetShare.ShouldBe(0);
    }

    [Fact]
    public void Short_recording_reports_partial_work_and_unreached_cooldown()
    {
        var result = WorkoutExecution.Assess(Stream((450, 300)), [
            new(StepKind.WarmUp, DistanceKm: 1), new(StepKind.Run, DistanceKm: 2), new(StepKind.CoolDown, DistanceKm: 1)])!;
        result.Stages[0].Coverage.ShouldBe(1, .001);
        result.Stages[1].Coverage.ShouldBe(.25, .001);
        result.Stages[2].Coverage.ShouldBe(0);
        result.Stages[2].PaceSecondsPerKm.ShouldBeNull();
    }

    [Fact]
    public void Stationary_pauses_do_not_count_as_work_but_stationary_timed_recovery_is_observable()
    {
        var result = WorkoutExecution.Assess(Stream((60, 300), (30, 0), (60, 300), (60, 0), (60, 300)), [
            new(StepKind.Run, Duration: TimeSpan.FromSeconds(120), Pace: Target),
            new(StepKind.Recover, Duration: TimeSpan.FromSeconds(60)), new(StepKind.Run, Duration: TimeSpan.FromSeconds(60), Pace: Target)])!;
        result.Stages[0].MovingSeconds.ShouldBe(120, .1);
        result.Stages[0].ElapsedSeconds.ShouldBe(150, .1);
        result.Stages[1].MovingSeconds.ShouldBe(0, .1);
        result.Stages[1].Coverage.ShouldBe(1, .001);
        result.Stages[2].Coverage.ShouldBe(1, .001);
    }

    [Fact]
    public void Sparse_or_implausible_samples_cannot_provide_stage_evidence()
    {
        WorkoutExecution.Assess([new(TimeSpan.Zero, 0), new(TimeSpan.FromSeconds(60), 200), new(TimeSpan.FromSeconds(120), 400)],
            [new(StepKind.Run, DistanceKm: 1)]).ShouldBeNull();
        WorkoutExecution.Assess([new(TimeSpan.Zero, 0), new(TimeSpan.FromSeconds(1), 200), new(TimeSpan.FromSeconds(2), 400)],
            [new(StepKind.Run, DistanceKm: 1)]).ShouldBeNull();
    }

    private static List<ActivitySample> WithGap(int seconds, double metres)
    {
        var samples = Stream((600, 300));
        for (var i = 301; i < samples.Count; i++)
            samples[i] = new(samples[i].Elapsed + TimeSpan.FromSeconds(seconds), samples[i].DistanceMetres + metres);
        return samples;
    }

    [Theory]
    [InlineData(16, 0)]
    [InlineData(200, 0)]
    [InlineData(200, 12)] // a few steps before pressing start again
    public void A_paused_watch_does_not_cost_the_workout_its_parts(int seconds, double metres)
    {
        var result = WorkoutExecution.Assess(WithGap(seconds, metres), [new(StepKind.Run, DistanceKm: 2, Pace: Target)]).ShouldNotBeNull();
        result.Stages[0].Coverage.ShouldBe(1, .001);
        result.Stages[0].MovingSeconds.ShouldBe(600, 5);
        result.Stages[0].PaceSecondsPerKm!.Value.ShouldBe(300, 3);
    }

    [Theory]
    [InlineData(40, 120)] // ran on without a signal
    [InlineData(300, 90)] // slow on average, but 90 m are missing
    [InlineData(20, 15)]
    public void Running_missing_from_the_recording_still_does(int seconds, double metres) =>
        WorkoutExecution.Assess(WithGap(seconds, metres), [new(StepKind.Run, DistanceKm: 2, Pace: Target)]).ShouldBeNull();

    [Fact]
    public void A_recovery_taken_with_the_watch_paused_lines_up_with_the_next_repeat()
    {
        var samples = Stream((300, 300), (300, 300));
        for (var i = 301; i < samples.Count; i++) samples[i] = samples[i] with { Elapsed = samples[i].Elapsed + TimeSpan.FromSeconds(90) };
        var result = WorkoutExecution.Assess(samples, [new(StepKind.Run, DistanceKm: 1, Pace: Target),
            new(StepKind.Recover, Duration: TimeSpan.FromSeconds(90)), new(StepKind.Run, DistanceKm: 1, Pace: Target)]).ShouldNotBeNull();
        result.Stages.Select(s => s.Coverage).ShouldAllBe(c => c > 0.98);
        result.Stages[2].PaceSecondsPerKm!.Value.ShouldBe(300, 3);
    }

    /// <summary>Four repeats with the whole rest taken on a paused watch, each stopped a little short of its kilometre.</summary>
    private static WorkoutExecution? StoppedShort(double shortBy)
    {
        var samples = new List<ActivitySample> { new(TimeSpan.Zero, 0) };
        for (var rep = 0; rep < 4; rep++)
        {
            if (rep > 0) samples.Add(samples[^1] with { Elapsed = samples[^1].Elapsed + TimeSpan.FromSeconds(90) });
            var (at, metres) = (samples[^1], 1000 - shortBy);
            for (var s = 1; s <= 300; s++) samples.Add(new(at.Elapsed + TimeSpan.FromSeconds(s), at.DistanceMetres + metres * s / 300));
        }

        return WorkoutExecution.Assess(samples, [new(StepKind.Repeat, Times: 4, Block: new SessionSteps([
            new(StepKind.Run, DistanceKm: 1, Pace: Target), new(StepKind.Recover, Duration: TimeSpan.FromSeconds(90))]))]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(15)]
    [InlineData(-3)]
    public void Pausing_just_short_of_a_repeat_still_starts_its_recovery(double shortBy) =>
        StoppedShort(shortBy).ShouldNotBeNull().Stages.Where(s => s.Kind == StepKind.Run)
            .ShouldAllBe(s => s.Coverage > 0.98 && Math.Abs(s.PaceSecondsPerKm!.Value - 300) < 6);

    [Fact]
    public void A_recovery_that_was_run_at_work_pace_is_not_the_recovery() => StoppedShort(60).ShouldBeNull();

    [Theory]
    [InlineData(30, 60)] // some of the jog, a pause, then the rest of it
    [InlineData(0, 90)] // a drink first, then the whole jog
    public void Still_jogging_after_a_paused_recovery_leaves_the_repeats_unread(int before, int after)
    {
        List<ActivitySample> samples = Stream((300, 300), (before, 420), (after, 420), (300, 300));
        for (var i = 301 + before; i < samples.Count; i++) samples[i] = samples[i] with { Elapsed = samples[i].Elapsed + TimeSpan.FromSeconds(60) };
        WorkoutExecution.Assess(samples, [new(StepKind.Run, DistanceKm: 1, Pace: Target),
            new(StepKind.Recover, Duration: TimeSpan.FromSeconds(90)), new(StepKind.Run, DistanceKm: 1, Pace: Target)]).ShouldBeNull();
    }

    [Fact]
    public void Small_distance_noise_does_not_invent_negative_progress()
    {
        var samples = Stream((120, 300));
        samples[30] = samples[30] with { DistanceMetres = samples[29].DistanceMetres - 1 };
        var result = WorkoutExecution.Assess(samples, [new(StepKind.Run, Duration: TimeSpan.FromSeconds(60))])!;
        result.Stages[0].RecordedMetres.ShouldBeGreaterThan(0);
        result.Stages[0].Coverage.ShouldBe(1, .001);
    }

    [Fact]
    public void Excessive_repeat_nesting_is_unavailable_instead_of_unbounded_work()
    {
        WorkoutExecution.Assess(Stream((60, 300)), [new(StepKind.Repeat, Times: 1000,
            Block: new SessionSteps([new(StepKind.Run, Duration: TimeSpan.FromSeconds(1))]))]).ShouldBeNull();
    }
    [Fact]
    public void Ambiguous_prescriptions_do_not_receive_an_execution_assessment()
    {
        var planned = new PlannedSessionMatch("Plan", SessionType.Easy, "Easy", 1, 290, 310)
        {
            Steps = [new(StepKind.Run, DistanceKm: 1, Pace: Target)],
        };
        new RunBuilder().Run(1000, 300).Record(planned).WorkoutExecution.ShouldNotBeNull();
        new RunBuilder().Run(1000, 300).Record(planned, planned with { Title = "Another workout" }).WorkoutExecution.ShouldBeNull();
    }

    [Fact]
    public void Refresh_replaces_evidence_and_does_not_extend_its_lifetime_separately()
    {
        var owner = Guid.NewGuid();
        var fetched = new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
        var recording = new ActivityRecording(fetched, ActivityKind.Run, Stream((120, 300)), DeviceTotals.None);
        var planned = new PlannedSessionMatch("Plan", SessionType.Easy, "Easy", 1, 290, 310)
        {
            Steps = [new(StepKind.Run, Duration: TimeSpan.FromSeconds(60))],
        };
        var run = Activity.Record(owner, recording, new DateOnly(2026, 11, 4), [planned], ActivityOrigin.Strava(42, fetched, false));
        run.WorkoutExecution.ShouldNotBeNull();
        run.CachedUntil.ShouldBe(fetched + StravaCache.Lifetime);
        var fresh = Activity.Record(owner, recording, new DateOnly(2026, 11, 4), [], ActivityOrigin.Strava(42, fetched.AddDays(1), false));
        run.RefreshFrom(fresh);
        run.WorkoutExecution.ShouldBeNull();
        run.CachedUntil.ShouldBe(fetched.AddDays(1) + StravaCache.Lifetime);
    }

    [Fact]
    public void Saying_it_was_another_planned_run_drops_a_reading_of_the_one_it_was_taken_for()
    {
        var tempo = new PlannedSessionMatch("Plan", SessionType.Tempo, "Tempo", 1, 290, 310, Shape: WorkShape.Continuous, WorkKm: 0.5)
        {
            Steps = [new(StepKind.Run, DistanceKm: 1, Pace: Target)],
        };
        var run = new RunBuilder().Run(1000, 300).Record(tempo);
        run.MatchTo(tempo with { FastestPaceSecondsPerKm = 280 });
        run.WorkoutExecution.ShouldNotBeNull();
        run.MatchTo(tempo with { SessionType = SessionType.Easy, Title = "Easy" });
        (run.PlannedSession!.Title, run.WorkoutExecution, run.Work).ShouldBe(("Easy", null, null));
    }

    [Fact]
    public void Missing_start_of_recording_is_not_assumed_to_be_the_warmup()
    {
        WorkoutExecution.Assess(Stream((120, 300)).Skip(30).ToArray(),
            [new(StepKind.WarmUp, Duration: TimeSpan.FromSeconds(60))]).ShouldBeNull();
    }

}
