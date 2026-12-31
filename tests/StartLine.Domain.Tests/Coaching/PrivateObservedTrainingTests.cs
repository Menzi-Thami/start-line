using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;
using StartLine.Domain.Tests.Activities;

namespace StartLine.Domain.Tests.Coaching;

public sealed class PrivateObservedTrainingTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(180)]
    [InlineData(600)]
    public void Declared_ultra_keeps_aid_stops_in_elapsed_time(int pause)
    {
        var race = Run(km: 56, pace: 400, race: true, pause: pause);
        var observed = PrivateObservedTraining.Assess(56, Today, Now, [race], [], [], []);
        observed.Results.ShouldHaveSingleItem().ElapsedSeconds.ShouldBe(22400 + pause);
        PrivateTrainingOutlook.AssessObservations(56, 22000, Today, observed.Results).CentralSeconds.ShouldBe(22400 + pause);
        Assess([race]).Results.ShouldBeEmpty();
        PrivateObservedTraining.Assess(56, Today, Now, [Run(km: 10, race: true)], [], [], []).Results.ShouldBeEmpty();
    }

    [Fact]
    public void Ultra_allowance_is_limited_to_declared_races_and_five_percent_of_elapsed_time()
    {
        PrivateObservedTraining.BenchmarkProblem(Run(km: 56, pace: 400, race: true, pause: 1200)).ShouldNotBeNull();
        PrivateObservedTraining.BenchmarkProblem(Run(km: 56, pace: 400, pause: 600)).ShouldNotBeNull();
        PrivateObservedTraining.BenchmarkProblem(Run(km: 42.195, pace: 400, race: true, pause: 180)).ShouldNotBeNull();
    }

    private static readonly DateOnly Today = new(2026, 10, 18);
    private static readonly DateTimeOffset Now = new(2026, 10, 18, 12, 0, 0, TimeSpan.Zero);
    private static Activity Run(int daysAgo = 1, double km = 5, double pace = 300, bool race = false,
        ActivityOrigin? origin = null, PlannedSessionMatch? planned = null, int pause = 0) =>
        Activity.Record(Guid.NewGuid(), new RunBuilder().Run(km * 1000, pace).Stand(pause).Build(), Today.AddDays(-daysAgo),
            planned == null ? [] : [planned], origin ?? ActivityOrigin.Strava(Random.Shared.NextInt64(1, long.MaxValue), Now, false, race));
    private static SessionCheckIn Rating(Activity run, int? effort, CheckInStatus status = CheckInStatus.Done, PainLevel pain = PainLevel.None) =>
        SessionCheckIn.Create(Guid.NewGuid(), run.LocalDate, run.PlannedSession?.SessionType ?? SessionType.Easy,
            new(status, status == CheckInStatus.Skipped ? null : effort, pain, pain == PainLevel.None ? null : BodyArea.Calf, ActivityId: status == CheckInStatus.Skipped ? null : run.Id));
    private static PrivateObservedEvidence Assess(Activity[] runs, SessionCheckIn[]? entries = null, PrivateRecordingFeedback[]? feedback = null,
        PrivateSession[]? sessions = null) => PrivateObservedTraining.Assess(42.195, Today, Now, runs, entries ?? [], feedback ?? [], sessions ?? []);

    /// <summary>A month of 8 km runs around 6:50/km, none of them marked.</summary>
    private static Activity[] UsualRuns() => [.. Enumerable.Range(1, 8).Select(i => Run(daysAgo: i * 4, km: 8, pace: 405 + i))];

    private static Activity TimeTrial() => Activity.Record(Guid.NewGuid(), new RunBuilder().Run(1000, 420).Run(5000, 300)
        .Run(1000, 420).Build(), Today, [], ActivityOrigin.Strava(99, Now, false, false));

    [Fact]
    public void An_unmarked_time_trial_counts_on_its_own_with_low_confidence()
    {
        var run = TimeTrial();
        var observed = Assess([run, .. UsualRuns()]);
        var result = observed.Results.ShouldHaveSingleItem();
        result.Id.ShouldBe(run.Id);
        result.Detected.ShouldBeTrue();
        result.Effort.ShouldBeNull();
        result.DistanceKm.ShouldBeInRange(4.97, 5.1);
        observed.Training.Recordings.Single(r => r.ActivityId == run.Id).Used.ShouldBeTrue();
        var outlook = PrivateTrainingOutlook.AssessObservations(42.195, 14400, Today, observed.Results);
        outlook.Status.ShouldBe("Estimate");
        outlook.Confidence.ShouldBe("Low");
    }

    [Fact]
    public void The_runners_own_word_beats_what_the_recording_shows()
    {
        var run = TimeTrial();
        Assess([run, .. UsualRuns()], feedback: [new(run.Id, false, null)]).Results.ShouldBeEmpty();
        Assess([run, .. UsualRuns()], [Rating(run, 9, pain: PainLevel.ChangedRunning)]).Results.ShouldBeEmpty();
        Assess([run, .. UsualRuns()], [Rating(run, 9, CheckInStatus.CutShort)]).Results.ShouldBeEmpty();
    }

    [Fact]
    public void Weeks_with_nothing_on_record_are_unknown_not_zero()
    {
        // Today is a Sunday, so 5 to 11 October is the last full week.
        var training = Assess([.. new[] { 7, 9, 11, 13 }.Select(day => Run(daysAgo: day, km: 14))]).Training;
        training.TypicalWeeklyKm.ShouldBe(56, 0.1);
        training.CompleteWeeks.ShouldBe(1);
        training.Weeks.Count(w => w.Complete && !w.Known).ShouldBeGreaterThan(3);
    }

    [Fact]
    public void Typed_distances_count_once_and_one_skip_does_not_establish_a_zero_week()
    {
        var recorded = Run(daysAgo: 7, km: 14);
        var training = Assess([recorded], [Typed(7, 14), Typed(9, 30), Rating(Run(daysAgo: 16), null, CheckInStatus.Skipped)]).Training;
        var known = training.Weeks.Where(w => w.Complete && w.Known).ToList();
        known.Select(w => Math.Round(w.DistanceKm)).ShouldBe([44]);
        training.LongestRunKm.ShouldBe(30);

        static SessionCheckIn Typed(int daysAgo, double km) => SessionCheckIn.Create(Guid.NewGuid(), Today.AddDays(-daysAgo), SessionType.Easy,
            new(CheckInStatus.Done, null, DistanceKm: km));
    }

    private static SessionCheckIn SavedRun(int daysAgo, double km = 8, int seconds = 3240) =>
        SessionCheckIn.Create(Guid.NewGuid(), Today.AddDays(-daysAgo), SessionType.Easy,
            new(CheckInStatus.Done, 3, DistanceKm: km, Duration: TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Owner_history_survives_loss_of_the_recording_without_copying_its_distance()
    {
        var saved = SavedRun(8);
        var recording = Run(daysAgo: 8, km: 8);
        var before = Assess([recording], [saved]).Training;
        var after = Assess([], [saved]).Training;
        before.Runs.ShouldBe(1);
        after.Runs.ShouldBe(1);
        after.DistanceKm.ShouldBe(8);
        after.TypicalWeeklyKm.ShouldBe(8);
        after.StravaRuns.ShouldBe(0);
        after.Recordings.ShouldBeEmpty();
        after.ExpiresAt.ShouldBeNull();
        Assess([], [Rating(recording, 3)]).Training.DistanceKm.ShouldBe(0);
    }

    [Fact]
    public void Previous_plan_entries_support_uploads_without_becoming_race_results()
    {
        var prior = new[] { SavedRun(2), SavedRun(6), SavedRun(10), SavedRun(43), SavedRun(-1) };
        var run = Run(km: 5, pace: 290, origin: ActivityOrigin.Upload);
        var result = PrivateObservedTraining.Assess(42.195, Today, Now, [run], [], [], [], prior);
        result.Training.Runs.ShouldBe(4);
        result.Training.DistanceKm.ShouldBe(29, 0.1);
        result.Results.ShouldHaveSingleItem().Id.ShouldBe(run.Id);
        PrivateObservedTraining.Assess(42.195, Today, Now, [], [], [], [], prior).Results.ShouldBeEmpty();
        PrivateObservedTraining.Assess(42.195, Today, Now, [run], [], [], [], prior[..2]).Results.ShouldBeEmpty();
    }

    [Fact]
    public void Replacement_and_archived_copies_never_multiply_the_same_day()
    {
        var result = PrivateObservedTraining.Assess(42.195, Today, Now, [], [SavedRun(2)], [], [],
            [SavedRun(2), SavedRun(3), SavedRun(3)]);
        result.Training.Runs.ShouldBe(2);
        result.Training.DistanceKm.ShouldBe(16);
    }

    [Fact]
    public void A_dream_time_is_judged_beside_the_training_target()
    {
        var outlook = new PrivateTrainingOutlook("Estimate", GoalVerdict.OnTrack, 14340, 13800, 14400, 14160, "Moderate", 2, Today, "", []);
        outlook.VerdictOn(TimeSpan.FromMinutes(239)).ShouldBe(GoalVerdict.OnTrack);
        outlook.VerdictOn(TimeSpan.FromMinutes(232)).ShouldBe(GoalVerdict.Stretch);
        outlook.VerdictOn(TimeSpan.FromMinutes(225)).ShouldBe(GoalVerdict.AtRisk);
        outlook.VerdictOn(null).ShouldBe(GoalVerdict.NotAssessed);
        (outlook with { ProjectionOnly = true }).VerdictOn(TimeSpan.FromMinutes(225)).ShouldBe(GoalVerdict.NotAssessed);
    }

    [Fact]
    public void Easy_runs_and_repetitions_never_become_a_race_time()
    {
        var reps = new RunBuilder().Run(2000, 420);
        for (var i = 0; i < 6; i++) reps = reps.Run(1000, 285).Run(200, 480);
        var intervals = Activity.Record(Guid.NewGuid(), reps.Run(1000, 420).Build(), Today, [], ActivityOrigin.Strava(98, Now, false, false));
        Assess([intervals, .. UsualRuns()]).Results.ShouldBeEmpty();
        Assess(UsualRuns()).Results.ShouldBeEmpty();
        Assess([TimeTrial()]).Results.ShouldBeEmpty("one run has nothing to be compared with");
    }

    [Fact]
    public void Declared_races_use_elapsed_time_without_inventing_an_effort_and_unknown_runs_need_confirmation()
    {
        var race = Run(race: true, pause: 30); var unknown = Run(daysAgo: 3);
        var observed = Assess([race, unknown]);
        observed.Training.Runs.ShouldBe(2);
        observed.Results.Count.ShouldBe(1);
        observed.Results[0].ElapsedSeconds.ShouldBe(1530);
        observed.Results[0].Effort.ShouldBeNull();
        observed.Results[0].DeclaredRace.ShouldBeTrue();
        observed.Training.Recordings.Single(r => r.ActivityId == unknown.Id).CanConfirm.ShouldBeTrue();
        var outlook = PrivateTrainingOutlook.AssessObservations(42.195, 14400, Today, observed.Results);
        outlook.Status.ShouldBe("Estimate");
        outlook.ProjectionOnly.ShouldBeTrue();
    }

    [Fact]
    public void Own_all_out_rating_is_reused_but_a_hard_unspecified_effort_still_needs_confirmation()
    {
        var allOut = Run(); var hard = Run(daysAgo: 3);
        var observed = Assess([allOut, hard], [Rating(allOut, 10), Rating(hard, 9)]);
        observed.Results.Select(r => r.Id).ShouldBe([allOut.Id]);
        observed.Training.Recordings.Single(r => r.ActivityId == hard.Id).Effort.ShouldBe(9);
        Assess([hard], [Rating(hard, 9)], [new(hard.Id, true, 9)]).Results.Single().Id.ShouldBe(hard.Id);
    }

    [Theory]
    [InlineData(CheckInStatus.Done, 3)]
    [InlineData(CheckInStatus.CutShort, 9)]
    [InlineData(CheckInStatus.SwappedForEasy, 9)]
    [InlineData(CheckInStatus.Skipped, 9)]
    public void Own_easy_or_incomplete_feedback_overrides_a_provider_race_and_old_confirmation(CheckInStatus status, int effort)
    {
        var run = Run(race: true);
        var evidence = Assess([run], [Rating(run, effort, status)], [new(run.Id, true, 9)]);
        evidence.Results.ShouldBeEmpty();
        evidence.Training.Recordings.Single().TrainingOnly.ShouldBeTrue();
        evidence.Training.Recordings.Single().CanConfirm.ShouldBeFalse();
    }

    [Fact]
    public void Training_only_classification_can_be_cleared_and_never_copies_measurements()
    {
        var run = Run(race: true);
        var result = Assess([run], feedback: [new(run.Id, false, null)]);
        result.Results.ShouldBeEmpty();
        result.Training.Recordings.Single().HasFeedback.ShouldBeTrue();
        Assess([run]).Results.Count.ShouldBe(1);
        typeof(PrivateRecordingFeedback).GetProperties().Select(p => p.Name).ShouldBe(["ActivityId", "HardEffort", "Effort"]);
    }

    [Fact]
    public void Pauses_mixed_workouts_and_split_spikes_inform_training_but_never_race_fitness()
    {
        var mixed = new PlannedSessionMatch("Synthetic", SessionType.Intervals, "Synthetic work", 5, 290, 310, Shape: WorkShape.Reps);
        var paused = Run(pause: 180, race: true);
        var intervals = Run(daysAgo: 3, race: true, planned: mixed);
        var spike = Activity.Record(Guid.NewGuid(), new RunBuilder().Run(1000, 100).Run(4000, 400).Build(), Today.AddDays(-5), [], ActivityOrigin.Strava(99, Now, false, true));
        var observed = Assess([paused, intervals, spike]);
        observed.Training.Runs.ShouldBe(3);
        observed.Training.DistanceKm.ShouldBe(15);
        observed.Results.ShouldBeEmpty();
        observed.Training.Recordings.ShouldAllBe(c => !c.CanConfirm);
    }

    [Fact]
    public void Same_day_ambiguity_never_moves_a_rating_to_another_run_but_an_explicit_link_is_used()
    {
        var first = Run(); var second = Run();
        var unlinked = SessionCheckIn.Create(Guid.NewGuid(), first.LocalDate, SessionType.Easy, new(CheckInStatus.Done, 10));
        Assess([first, second], [unlinked]).Results.ShouldBeEmpty();
        Assess([first, second], [Rating(second, 10)]).Results.Single().Id.ShouldBe(second.Id);
        // A rating linked to an unavailable recording cannot be reassigned by date.
        Assess([first], [Rating(second, 10)]).Results.ShouldBeEmpty();
    }

    [Fact]
    public void Expired_future_nonrunning_and_duplicate_recordings_do_not_manufacture_coverage()
    {
        var current = Run();
        var expired = Run(origin: ActivityOrigin.Strava(2, Now - StravaCache.Lifetime, false, true));
        Should.Throw<DomainException>(() => Activity.Record(Guid.NewGuid(), new RunBuilder().Kind(ActivityKind.Other).Run(5000, 300).Build(), Today, []));
        var result = Assess([current, current, expired, Run(daysAgo: -1), Run(daysAgo: 43)]);
        result.Training.Runs.ShouldBe(1);
        result.Training.StravaRuns.ShouldBe(1);
        result.Training.ExpiresAt.ShouldBe(current.CachedUntil);
    }

    [Fact]
    public void Missing_endurance_evidence_widens_the_slow_end_and_withholds_readiness_without_changing_speed()
    {
        var evidence = Assess([Run(race: true)]);
        var speed = PrivateTrainingOutlook.AssessObservations(42.195, 14400, Today, evidence.Results);
        var contextual = PrivateObservedTraining.WithContext(speed, evidence.Training, 42.195);
        contextual.CentralSeconds.ShouldBe(speed.CentralSeconds);
        contextual.LowerSeconds.ShouldBe(speed.LowerSeconds);
        contextual.UpperSeconds.ShouldNotBeNull().ShouldBeGreaterThan(speed.UpperSeconds!.Value);
        contextual.ProjectionOnly.ShouldBeTrue();
        contextual.GoalVerdict.ShouldBe(GoalVerdict.NotAssessed);
        contextual.Confidence.ShouldBe("Low");
        contextual.Reasons.ShouldContain(s => s.Contains("Missing recordings are not missed workouts", StringComparison.Ordinal));
    }

    private static Activity Quality(int daysAgo, double pace = 300) => Run(daysAgo, pace: pace, planned: new PlannedSessionMatch("Synthetic", SessionType.Tempo, "Synthetic tempo", 5, 290, 310)
    {
        Steps = [new(StepKind.Run, DistanceKm: 5, Zone: PaceZone.Tempo,
            Pace: new(Pace.FromSecondsPerKilometre(290), Pace.FromSecondsPerKilometre(310)))]
    });

    [Fact]
    public void Review_a_slower_target_only_after_repeated_misses_and_a_supported_slower_estimate()
    {
        var outlook = new PrivateTrainingOutlook("Estimate", GoalVerdict.AtRisk, 13200, 14000, 15500, 14800, "Moderate", 2, Today, "", []);
        bool Suggest(PrivateTrainingOutlook estimate, params Activity[] runs)
        {
            var training = Assess(runs).Training with { CompleteWeeks = 4, TypicalWeeklyKm = 50, LongestRunKm = 28 };
            return PrivateObservedTraining.WithContext(estimate, training, 42.195).ReviewSlowerGoal;
        }
        var first = Quality(2, 355);
        var second = Quality(8, 355);
        Suggest(outlook, first, second).ShouldBeTrue();
        Suggest(outlook, first).ShouldBeFalse();
        Suggest(outlook, first, Quality(2, 355)).ShouldBeFalse();
        Suggest(outlook, first, Quality(22, 355)).ShouldBeFalse();
        Suggest(outlook, first, second, Quality(1)).ShouldBeFalse();
        Suggest(outlook with { ProjectionOnly = true }, first, second).ShouldBeFalse();
        Suggest(outlook with { GoalSeconds = 14400 }, first, second).ShouldBeFalse();
    }

    [Fact]
    public void Repeated_comfortable_on_target_quality_supports_only_a_progression_suggestion()
    {
        var first = Quality(2); var second = Quality(6);
        var evidence = Assess([first, second], [Rating(first, 6), Rating(second, 6)]);
        evidence.Training.QualityRuns.ShouldBe(2);
        evidence.Training.Advice.ShouldBe("ReviewProgression");
        evidence.Results.ShouldBeEmpty();
        Assess([first, second]).Training.Advice.ShouldBe("KeepSteady");
        var noPain = Rating(second, 6);
        Assess([first, second], [Rating(first, 9), noPain]).Training.Advice.ShouldBe("HoldIntensity");
        Assess([first, second], [Rating(first, 9), Rating(second, 9)]).Training.Advice.ShouldBe("ReviewRecovery");
        // Missing provider data must not hide the runner's own pain.
        Assess([], [Rating(first, 6, pain: PainLevel.ChangedRunning)]).Training.Advice.ShouldBe("ReviewRecovery");
    }

    [Fact]
    public void Completing_only_some_repetitions_cannot_support_progression_even_when_those_reps_feel_easy()
    {
        var guide = new PaceRange(Pace.FromSecondsPerKilometre(290), Pace.FromSecondsPerKilometre(310));
        var planned = new PlannedSessionMatch("Synthetic", SessionType.Tempo, "Synthetic repetitions", 8.8, 290, 310, Shape: WorkShape.Reps)
        {
            Steps = [new(StepKind.WarmUp, DistanceKm: 1),
                new(StepKind.Repeat, Times: 3, Block: new SessionSteps([
                    new(StepKind.Run, Duration: TimeSpan.FromMinutes(8), Zone: PaceZone.Tempo, Pace: guide),
                    new(StepKind.Recover, Duration: TimeSpan.FromSeconds(90))])),
                new(StepKind.CoolDown, DistanceKm: 1)]
        };
        var partial = Activity.Record(Guid.NewGuid(), new RunBuilder().Run(1000, 420)
            .Run(1600, 300).Stand(90).Run(1600, 300).Stand(90).Build(), Today.AddDays(-2), [planned]);
        var complete = Quality(6);
        Assess([partial, complete], [Rating(partial, 6), Rating(complete, 6)]).Training.Advice.ShouldBe("KeepSteady");
    }

    [Fact]
    public void Provider_race_metadata_refreshes_with_its_source_and_cannot_be_forged_on_an_upload()
    {
        var run = Run(race: true);
        var fresh = Activity.Record(run.RunnerId, new RunBuilder().Run(5000, 300).Build(), run.LocalDate, [],
            ActivityOrigin.Strava(long.Parse(run.ExternalId!, System.Globalization.CultureInfo.InvariantCulture), Now.AddDays(1), false));
        run.RefreshFrom(fresh);
        run.ProviderRace.ShouldBeFalse();
        Run(origin: ActivityOrigin.Upload with { ProviderRace = true }).ProviderRace.ShouldBeFalse();
    }
}
