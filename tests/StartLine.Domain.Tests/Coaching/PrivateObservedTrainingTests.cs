using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;
using StartLine.Domain.Tests.Activities;

namespace StartLine.Domain.Tests.Coaching;

public sealed class PrivateObservedTrainingTests
{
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

    [Fact]
    public void Embedded_elapsed_effort_is_visible_without_creating_a_benchmark()
    {
        var run = Activity.Record(Guid.NewGuid(), new RunBuilder().Run(1000, 420).Run(5000, 300)
            .Run(1000, 420).Build(), Today, [], ActivityOrigin.Strava(99, Now, false, false));
        var observed = Assess([run]);
        observed.Results.ShouldBeEmpty();
        var reference = observed.Training.PaceReference.ShouldNotBeNull();
        reference.DistanceKm.ShouldBe(5d);
        reference.ElapsedSeconds.ShouldBeInRange(1498, 1502);
        reference.EquivalentSeconds.ShouldBeGreaterThan(reference.ElapsedSeconds);
        Assess([run], feedback: [new(run.Id, false, null)]).Training.PaceReference.ShouldBeNull();
    }

    [Fact]
    public void Short_stale_and_paused_runs_do_not_create_a_reference()
    {
        Assess([Run(km: 4), Run(daysAgo: 43), Run(pause: 300)]).Training.PaceReference.ShouldBeNull();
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

    private static Activity Quality(int daysAgo) => Run(daysAgo, planned: new PlannedSessionMatch("Synthetic", SessionType.Tempo, "Synthetic tempo", 5, 290, 310)
    {
        Steps = [new(StepKind.Run, DistanceKm: 5, Zone: PaceZone.Tempo,
            Pace: new(Pace.FromSecondsPerKilometre(290), Pace.FromSecondsPerKilometre(310)))]
    });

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
