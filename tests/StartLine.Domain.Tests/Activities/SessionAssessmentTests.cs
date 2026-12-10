using System.Text.Json;
using StartLine.Domain.Activities;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Activities;

public sealed class SessionAssessmentTests
{
    private static readonly PaceRange Easy = new(Pace.FromSecondsPerKilometre(400), Pace.FromSecondsPerKilometre(460));
    private static readonly PaceRange Work = new(Pace.FromSecondsPerKilometre(290), Pace.FromSecondsPerKilometre(310));

    private static SessionStep Run(double km, PaceRange pace, PaceZone zone = PaceZone.Easy) => new(StepKind.Run, DistanceKm: km, Zone: zone, Pace: pace);

    private static PlannedSessionMatch Planned(SessionType type, double km, params SessionStep[] steps) =>
        new("Synthetic plan", type, type.ToString(), km, 400, 460,
            EasyFastestPaceSecondsPerKm: 400, EasySlowestPaceSecondsPerKm: 460)
        { Steps = steps };

    [Theory]
    [InlineData(SessionType.Easy)]
    [InlineData(SessionType.Recovery)]
    [InlineData(SessionType.LongRun)]
    [InlineData(SessionType.MediumLongRun)]
    public void Slower_easy_running_is_within_one_sided_guidance_without_proving_subjective_effort(SessionType type)
    {
        var run = new RunBuilder().Run(5000, 600).Record(Planned(type, 5, Run(5, Easy)));
        var result = SessionAssessment.Assess(run);
        result.Completion.ShouldBe(SessionCompletion.PlannedVolumeRecorded);
        result.Execution.ShouldBe(SessionExecution.WithinGuide);
        result.Confidence.ShouldBe(AssessmentConfidence.Estimated);
        result.Alignment.ShouldBe(AssessmentAlignment.WholeRecording);
        result.GuideSlowestSecondsPerKm.ShouldBeNull();
        result.ObservedPaceSecondsPerKm.ShouldBe(600);
    }

    [Fact]
    public void Above_easy_guidance_is_an_estimated_observation_and_not_a_failed_workout()
    {
        var run = new RunBuilder().Run(5000, 300).Record(Planned(SessionType.Easy, 5, Run(5, Easy)));
        var result = SessionAssessment.Assess(run);
        result.Execution.ShouldBe(SessionExecution.AboveEasyGuide);
        result.Confidence.ShouldBe(AssessmentConfidence.Estimated);
    }

    [Fact]
    public void Easy_base_drives_easy_with_strides_without_pace_grades_or_completion_claims_for_the_short_parts()
    {
        var strides = new SessionStep(StepKind.Repeat, Times: 6, Block: new SessionSteps([
            new(StepKind.Run, Duration: TimeSpan.FromSeconds(20), Zone: PaceZone.Interval, Pace: Work),
            new(StepKind.Recover, Duration: TimeSpan.FromSeconds(60), Zone: PaceZone.Recovery, Pace: Easy)]));
        var recording = new RunBuilder().Run(3700, 438).Stand(40);
        for (var i = 0; i < 6; i++) recording.Run(100, 225).Run(116.6666667, 720);
        var activity = recording.Record(Planned(SessionType.EasyWithStrides, 5, Run(3.7, Easy), strides));
        var raw = JsonSerializer.Serialize(activity.WorkoutExecution);
        var assessment = SessionAssessment.Assess(activity);
        assessment.Execution.ShouldBe(SessionExecution.WithinGuide);
        assessment.Completion.ShouldBe(SessionCompletion.PlannedVolumeRecorded);
        assessment.Alignment.ShouldBe(AssessmentAlignment.Inferred);
        assessment.Stages.Count.ShouldBe(13);
        assessment.Stages.Where(s => s.Purpose == StagePurpose.Stride).Count().ShouldBe(6);
        assessment.Stages.Skip(1).ShouldAllBe(s => s.Observation == StageObservation.NotPaceAssessed);
        assessment.Stages.ShouldAllBe(s => s.Confidence != AssessmentConfidence.Recorded);
        JsonSerializer.Serialize(activity.WorkoutExecution).ShouldBe(raw);
    }

    [Theory]
    [InlineData(SessionType.Intervals)]
    [InlineData(SessionType.CruiseIntervals)]
    [InlineData(SessionType.Fartlek)]
    [InlineData(SessionType.RacePace)]
    public void Sustained_work_repetitions_are_each_compared_as_estimates_while_support_stays_ungraded(SessionType type)
    {
        var repeat = new SessionStep(StepKind.Repeat, Times: 2, Block: new SessionSteps([
            Run(1, Work, PaceZone.Interval), new(StepKind.Recover, Duration: TimeSpan.FromSeconds(60), Pace: Easy)]));
        var activity = new RunBuilder().Run(1000, 450).Run(1000, 500).Run(100, 600).Run(1000, 500).Run(100, 600).Run(1000, 450)
            .Record(Planned(type, 4.2, new(StepKind.WarmUp, DistanceKm: 1, Pace: Easy), repeat, new(StepKind.CoolDown, DistanceKm: 1, Pace: Easy)));
        var result = SessionAssessment.Assess(activity);
        result.Completion.ShouldBe(SessionCompletion.PlannedVolumeRecorded);
        result.Execution.ShouldBe(SessionExecution.SlowerThanGuide);
        result.Confidence.ShouldBe(AssessmentConfidence.Estimated);
        result.Alignment.ShouldBe(AssessmentAlignment.Inferred);
        result.ObservedPaceSecondsPerKm.ShouldBe(500);
        result.GuideFastestSecondsPerKm.ShouldBe(290);
        result.GuideSlowestSecondsPerKm.ShouldBe(310);
        var work = result.Stages.Where(s => s.Purpose == StagePurpose.Work).ToList();
        work.Count.ShouldBe(2);
        work.ShouldAllBe(s => s.Observation == StageObservation.SlowerThanGuide && s.Limit == StageLimit.None
            && s.Confidence == AssessmentConfidence.Estimated);
        result.Stages.Where(s => s.Purpose != StagePurpose.Work).ShouldAllBe(s =>
            s.Observation == StageObservation.NotPaceAssessed && s.Limit == StageLimit.SupportingPart);
        result.Stages.ShouldAllBe(s => s.Confidence != AssessmentConfidence.Recorded);
    }

    [Fact]
    public void Hill_repetitions_keep_effort_guidance_without_flat_road_pace_grades()
    {
        var repeat = new SessionStep(StepKind.Repeat, Times: 2, Block: new SessionSteps([
            Run(1, Work, PaceZone.Interval), new(StepKind.Recover, Duration: TimeSpan.FromSeconds(60), Pace: Easy)]));
        var activity = new RunBuilder().Run(1000, 450).Run(1000, 300).Run(100, 600).Run(1000, 300).Run(100, 600).Run(1000, 450)
            .Record(Planned(SessionType.Hills, 4.2, new(StepKind.WarmUp, DistanceKm: 1, Pace: Easy), repeat, new(StepKind.CoolDown, DistanceKm: 1, Pace: Easy)));
        var result = SessionAssessment.Assess(activity);
        result.Execution.ShouldBe(SessionExecution.NeedsRunnerCheck);
        result.Confidence.ShouldBe(AssessmentConfidence.Unknown);
        result.Stages.ShouldAllBe(s => s.Observation == StageObservation.NotPaceAssessed);
        result.Stages.Where(s => s.Purpose == StagePurpose.Work).ShouldAllBe(s => s.Limit == StageLimit.EffortOnly);
    }

    private static readonly PaceRange TempoGuide = new(Pace.FromSecondsPerKilometre(335), Pace.FromSecondsPerKilometre(350));

    private static PlannedSessionMatch TimedTempoRepeats(bool nested)
    {
        var work = new SessionStep(StepKind.Run, Duration: TimeSpan.FromMinutes(8), Zone: PaceZone.Tempo, Pace: TempoGuide);
        var jog = new SessionStep(StepKind.Recover, Duration: TimeSpan.FromSeconds(90), Zone: PaceZone.Recovery, Pace: Easy);
        var warm = new SessionStep(StepKind.WarmUp, Duration: TimeSpan.FromMinutes(10), Pace: Easy);
        var cool = new SessionStep(StepKind.CoolDown, Duration: TimeSpan.FromMinutes(10), Pace: Easy);
        SessionStep[] steps = nested
            ? [warm, new(StepKind.Repeat, Times: 3, Block: new SessionSteps([work, jog])), cool]
            : [warm, work, jog, work, jog, work, jog, cool];
        return Planned(SessionType.Tempo, 10, steps) with { Shape = WorkShape.Reps, WorkZone = PaceZone.Tempo };
    }

    private static Activity TempoRecording(PlannedSessionMatch planned, params double[] reps)
    {
        var recording = new RunBuilder().Run(600 * 1000 / 450.0, 450);
        foreach (var pace in reps) recording.Run(480 * 1000 / pace, pace).Stand(90);
        return recording.Run(600 * 1000 / 450.0, 450).Record(planned);
    }

    [Fact]
    public void Timed_tempo_repeats_show_each_rep_against_its_frozen_guide_within_slower_and_faster()
    {
        var result = SessionAssessment.Assess(TempoRecording(TimedTempoRepeats(nested: true), 342, 380, 308));
        var work = result.Stages.Where(s => s.Purpose == StagePurpose.Work).Select(s => s.Observation).ToList();
        work.ShouldBe([StageObservation.WithinGuide, StageObservation.SlowerThanGuide, StageObservation.FasterThanGuide]);
        // One fast rep and one slow rep never average into a pass.
        result.Execution.ShouldBe(SessionExecution.NeedsRunnerCheck);
        result.Confidence.ShouldBe(AssessmentConfidence.Estimated);
        result.Stages.Where(s => s.Purpose == StagePurpose.Recovery).ShouldAllBe(s =>
            s.Observation == StageObservation.NotPaceAssessed && s.Limit == StageLimit.SupportingPart);
        result.Stages[0].Purpose.ShouldBe(StagePurpose.WarmUp);
        result.Stages[0].Observation.ShouldBe(StageObservation.NotPaceAssessed);
    }

    [Theory]
    [InlineData(new double[] { 342, 340, 345 }, SessionExecution.WithinGuide)]
    [InlineData(new double[] { 300, 342, 345 }, SessionExecution.FasterThanGuide)]
    [InlineData(new double[] { 342, 345, 390 }, SessionExecution.SlowerThanGuide)]
    public void The_session_summary_considers_every_work_rep_and_faster_is_not_a_stronger_pass(double[] reps, SessionExecution expected)
    {
        var result = SessionAssessment.Assess(TempoRecording(TimedTempoRepeats(nested: true), reps));
        result.Execution.ShouldBe(expected);
        result.GuideFastestSecondsPerKm.ShouldBe(335);
        result.GuideSlowestSecondsPerKm.ShouldBe(350);
        // The combined work pace is all work time over all work distance, not the fastest rep.
        var expectedPace = 3 * 480 / reps.Sum(p => 480 / p);
        result.ObservedPaceSecondsPerKm!.Value.ShouldBe(expectedPace, 0.2);
    }

    [Fact]
    public void Nested_and_flattened_repeats_give_the_same_observations_after_a_json_round_trip()
    {
        var nested = TempoRecording(TimedTempoRepeats(nested: true), 342, 380, 308);
        var flat = TempoRecording(TimedTempoRepeats(nested: false), 342, 380, 308);
        var reloaded = JsonSerializer.Deserialize<WorkoutExecution>(JsonSerializer.Serialize(nested.WorkoutExecution))!;
        reloaded.Stages.Count.ShouldBe(nested.WorkoutExecution!.Stages.Count);
        var a = SessionAssessment.Assess(nested);
        var b = SessionAssessment.Assess(flat);
        b.Stages.ShouldBe(a.Stages);
        b.Execution.ShouldBe(a.Execution);
    }

    [Fact]
    public void A_missing_rep_or_a_partly_recorded_rep_is_explained_and_never_becomes_a_pass()
    {
        // Only two of the three reps were recorded before the watch stopped.
        var recording = new RunBuilder().Run(600 * 1000 / 450.0, 450);
        recording.Run(480 * 1000 / 342.0, 342).Stand(90).Run(480 * 1000 / 340.0, 340).Stand(90).Run(240 * 1000 / 345.0, 345);
        var result = SessionAssessment.Assess(recording.Record(TimedTempoRepeats(nested: true)));
        var work = result.Stages.Where(s => s.Purpose == StagePurpose.Work).ToList();
        work[0].Observation.ShouldBe(StageObservation.WithinGuide);
        work[1].Observation.ShouldBe(StageObservation.WithinGuide);
        work[2].Observation.ShouldBe(StageObservation.NotPaceAssessed);
        work[2].Limit.ShouldBe(StageLimit.PartlyRecorded);
        result.Execution.ShouldBe(SessionExecution.NeedsRunnerCheck);
        result.Completion.ShouldBe(SessionCompletion.ShorterThanPlanned);
    }

    [Fact]
    public void Short_interval_reps_show_their_pace_but_are_not_compared_or_summarised()
    {
        var repeat = new SessionStep(StepKind.Repeat, Times: 4, Block: new SessionSteps([
            Run(0.4, Work, PaceZone.Interval), new(StepKind.Recover, Duration: TimeSpan.FromSeconds(90), Pace: Easy)]));
        var recording = new RunBuilder().Run(1000, 450);
        for (var i = 0; i < 4; i++) recording.Run(400, 300).Stand(90);
        var result = SessionAssessment.Assess(recording.Run(1000, 450).Record(Planned(SessionType.Intervals, 3.6,
            new(StepKind.WarmUp, DistanceKm: 1, Pace: Easy), repeat, new(StepKind.CoolDown, DistanceKm: 1, Pace: Easy))));
        result.Stages.Where(s => s.Purpose == StagePurpose.Work).ShouldAllBe(s =>
            s.Observation == StageObservation.NotPaceAssessed && s.Limit == StageLimit.ShortEffort);
        result.Execution.ShouldBe(SessionExecution.NeedsRunnerCheck);
        result.Confidence.ShouldBe(AssessmentConfidence.Unknown);
    }

    [Theory]
    [InlineData(300, SessionExecution.WithinGuide)]
    [InlineData(450, SessionExecution.SlowerThanGuide)]
    [InlineData(240, SessionExecution.FasterThanGuide)]
    public void Sustained_tempo_work_gets_a_qualified_observation_separate_from_support_and_total_volume(double pace, SessionExecution expected)
    {
        var activity = new RunBuilder().Run(2000, 500).Run(3000, pace).Run(1500, 600)
            .Record(Planned(SessionType.Tempo, 6.5, new(StepKind.WarmUp, DistanceKm: 2, Pace: Easy),
                Run(3, Work, PaceZone.Tempo), new(StepKind.CoolDown, DistanceKm: 1.5, Pace: Easy)));
        var result = SessionAssessment.Assess(activity);
        result.Execution.ShouldBe(expected);
        result.ObservedPaceSecondsPerKm.ShouldBe(pace);
        result.Confidence.ShouldBe(AssessmentConfidence.Estimated);
        result.Alignment.ShouldBe(AssessmentAlignment.Inferred);
        result.Stages[0].Observation.ShouldBe(StageObservation.NotPaceAssessed);
        result.Stages[2].Observation.ShouldBe(StageObservation.NotPaceAssessed);
    }

    [Theory]
    [InlineData(SessionType.LongRunFastFinish)]
    [InlineData(SessionType.LongRunRacePace)]
    public void Sustained_faster_part_of_long_or_progression_run_keeps_its_own_guidance(SessionType type)
    {
        var activity = new RunBuilder().Run(5000, 440).Run(3000, 360)
            .Record(Planned(type, 8, Run(5, Easy), Run(3, Work, PaceZone.Race)));
        var assessment = SessionAssessment.Assess(activity);
        assessment.Execution.ShouldBe(SessionExecution.NeedsRunnerCheck);
        assessment.ObservedPaceSecondsPerKm.ShouldBe(360);
        assessment.Stages[0].Observation.ShouldBe(StageObservation.WithinGuide);
        assessment.Stages[1].Observation.ShouldBe(StageObservation.SlowerThanGuide);
    }

    [Fact]
    public void Race_reference_uses_elapsed_pace_including_stops_and_does_not_claim_an_official_finish()
    {
        var activity = new RunBuilder().Run(2000, 300).Stand(180).Run(3000, 300)
            .Record(Planned(SessionType.Race, 5, Run(5, Work, PaceZone.Race)));
        var result = SessionAssessment.Assess(activity);
        result.Purpose.ShouldBe(SessionPurpose.Race);
        result.Completion.ShouldBe(SessionCompletion.PlannedVolumeRecorded);
        result.ObservedPaceSecondsPerKm.ShouldBe(336);
        result.Execution.ShouldBe(SessionExecution.SlowerThanGuide);
        result.Confidence.ShouldBe(AssessmentConfidence.Estimated);
        result.Stages[0].Observation.ShouldBe(StageObservation.NotPaceAssessed);
    }

    [Theory]
    [InlineData(440, 300, SessionExecution.WithinGuide)]
    [InlineData(300, 300, SessionExecution.NeedsRunnerCheck)]
    [InlineData(440, 440, SessionExecution.NeedsRunnerCheck)]
    public void Progression_describes_all_sustained_sections_not_only_the_fast_finish(double earlyPace, double finishPace, SessionExecution expected)
    {
        var activity = new RunBuilder().Run(3000, earlyPace).Run(3000, finishPace)
            .Record(Planned(SessionType.ProgressionRun, 6, Run(3, Easy), Run(3, Work, PaceZone.Tempo)));
        var assessment = SessionAssessment.Assess(activity);
        assessment.Execution.ShouldBe(expected);
        assessment.ObservedPaceSecondsPerKm.ShouldBeNull();
        assessment.GuideFastestSecondsPerKm.ShouldBeNull();
        assessment.Confidence.ShouldBe(AssessmentConfidence.Estimated);
    }

    [Fact]
    public void A_recording_window_for_only_one_progression_section_is_not_a_progression_pass()
    {
        var activity = new RunBuilder().Run(3000, 300)
            .Record(Planned(SessionType.ProgressionRun, 3, Run(3, Work, PaceZone.Tempo)));
        SessionAssessment.Assess(activity).Execution.ShouldBe(SessionExecution.NeedsRunnerCheck);
    }

    [Fact]
    public void A_long_run_cannot_claim_the_faster_finish_from_a_good_easy_baseline_alone()
    {
        var activity = new RunBuilder().Run(5000, 440).Run(100, 300)
            .Record(Planned(SessionType.LongRunFastFinish, 8, Run(5, Easy), Run(3, Work, PaceZone.Race)));
        var assessment = SessionAssessment.Assess(activity);
        assessment.Execution.ShouldBe(SessionExecution.NeedsRunnerCheck);
        assessment.Completion.ShouldBe(SessionCompletion.ShorterThanPlanned);
        assessment.Stages[0].Observation.ShouldBe(StageObservation.WithinGuide);
        assessment.Stages[1].Observation.ShouldBe(StageObservation.NotPaceAssessed);
    }

    [Fact]
    public void Pure_timed_session_uses_time_and_never_its_estimated_kilometres_again()
    {
        List<SessionStep> transient = [new(StepKind.Run, Duration: TimeSpan.FromMinutes(30), Pace: Easy, Zone: PaceZone.Easy)];
        var activity = new RunBuilder().Run(3000, 600).Record(Planned(SessionType.Easy, 10) with { Steps = transient });
        transient.Clear();
        var assessment = SessionAssessment.Assess(activity);
        assessment.Completion.ShouldBe(SessionCompletion.PlannedVolumeRecorded);
        assessment.Execution.ShouldBe(SessionExecution.WithinGuide);
    }

    [Theory]
    [InlineData(SessionType.ProgressionRun)]
    [InlineData(SessionType.LongRunFastFinish)]
    [InlineData(SessionType.LongRunRacePace)]
    public void Frozen_windows_keep_rounded_easy_and_work_guides_after_transient_steps_are_gone(SessionType type)
    {
        var easy = new PaceRange(Pace.FromSecondsPerKilometre(400.4), Pace.FromSecondsPerKilometre(459.6));
        List<SessionStep> transient = [Run(3, easy), Run(3, Work, PaceZone.Tempo)];
        var planned = Planned(type, 6) with { Zone = PaceZone.Tempo, Shape = WorkShape.Continuous, WorkZone = PaceZone.Tempo, Steps = transient };
        var activity = new RunBuilder().Run(3000, 500).Run(3000, 300).Record(planned);
        var before = SessionAssessment.Assess(activity);

        transient.Clear();

        var after = SessionAssessment.Assess(activity);
        JsonSerializer.Serialize(after).ShouldBe(JsonSerializer.Serialize(before));
        after.Completion.ShouldBe(SessionCompletion.PlannedVolumeRecorded);
        after.Execution.ShouldBe(SessionExecution.WithinGuide);
        after.Stages[0].Purpose.ShouldBe(StagePurpose.Main);
        after.Stages[0].Observation.ShouldBe(StageObservation.WithinGuide);
        after.Stages[1].Purpose.ShouldBe(StagePurpose.Work);
        after.Stages[1].Observation.ShouldBe(StageObservation.WithinGuide);
    }

    [Theory]
    [InlineData(WorkShape.Reps)]
    [InlineData(WorkShape.Steady)]
    public void Flattened_repeated_work_is_compared_from_frozen_windows_when_transient_steps_are_gone(WorkShape shape)
    {
        List<SessionStep> transient = [new(StepKind.WarmUp, DistanceKm: 1, Pace: Easy), Run(1, Work, PaceZone.Race),
            new(StepKind.Recover, Duration: TimeSpan.FromSeconds(60)), Run(1, Work, PaceZone.Race)];
        var planned = Planned(SessionType.RacePace, 3.1) with { Shape = shape, WorkZone = PaceZone.Race, Steps = transient };
        var activity = new RunBuilder().Run(1000, 450).Run(1000, 300).Stand(60).Run(1000, 300).Record(planned);
        transient.Clear();

        var result = SessionAssessment.Assess(activity);
        result.Execution.ShouldBe(SessionExecution.WithinGuide);
        result.Confidence.ShouldBe(AssessmentConfidence.Estimated);
        result.Alignment.ShouldBe(AssessmentAlignment.Inferred);
        result.Stages.Where(s => s.Purpose == StagePurpose.Work).ShouldAllBe(s => s.Observation == StageObservation.WithinGuide);
        result.Stages.Where(s => s.Purpose != StagePurpose.Work).ShouldAllBe(s => s.Observation == StageObservation.NotPaceAssessed);
    }

    [Fact]
    public void Multiple_work_windows_without_recoveries_are_estimates_not_proof_of_continuous_work()
    {
        List<SessionStep> transient = [new(StepKind.Repeat, Times: 2, Block: new SessionSteps([Run(1, Work, PaceZone.Race)]))];
        var planned = Planned(SessionType.RacePace, 2) with { Shape = WorkShape.ByEffort, Steps = transient };
        var activity = new RunBuilder().Run(2000, 300).Record(planned);
        transient.Clear();

        var result = SessionAssessment.Assess(activity);
        result.Completion.ShouldBe(SessionCompletion.PlannedVolumeRecorded);
        result.Execution.ShouldBe(SessionExecution.WithinGuide);
        result.Confidence.ShouldBe(AssessmentConfidence.Estimated);
        result.Alignment.ShouldBe(AssessmentAlignment.Inferred);
        result.Stages.ShouldAllBe(stage => stage.Confidence == AssessmentConfidence.Estimated);
    }

    [Fact]
    public void Identical_flattened_work_windows_cannot_prove_progression()
    {
        List<SessionStep> transient = [new(StepKind.Repeat, Times: 2, Block: new SessionSteps([Run(1, Work, PaceZone.Tempo)]))];
        var planned = Planned(SessionType.ProgressionRun, 2) with { Shape = WorkShape.ByEffort, Steps = transient };
        var activity = new RunBuilder().Run(2000, 300).Record(planned);
        transient.Clear();

        var result = SessionAssessment.Assess(activity);
        result.Completion.ShouldBe(SessionCompletion.PlannedVolumeRecorded);
        result.Execution.ShouldBe(SessionExecution.NeedsRunnerCheck);
        result.Confidence.ShouldBe(AssessmentConfidence.Unknown);
    }

    [Fact]
    public void Timed_recovery_can_be_stationary_but_does_not_substitute_for_active_time()
    {
        var planned = Planned(SessionType.Intervals, 10,
            new(StepKind.Run, Duration: TimeSpan.FromSeconds(120), Pace: Work),
            new(StepKind.Recover, Duration: TimeSpan.FromSeconds(60), Pace: Easy),
            new(StepKind.Run, Duration: TimeSpan.FromSeconds(120), Pace: Work));
        var enough = new RunBuilder().Run(400, 300).Stand(60).Run(400, 300).Record(planned);
        SessionAssessment.Assess(enough).Completion.ShouldBe(SessionCompletion.PlannedVolumeRecorded);
        var tooLittle = new RunBuilder().Run(200, 300).Stand(180).Run(200, 300).Record(planned);
        SessionAssessment.Assess(tooLittle).Completion.ShouldBe(SessionCompletion.ShorterThanPlanned);
    }

    [Fact]
    public void Partial_recorded_volume_stays_separate_from_the_pace_observation()
    {
        var activity = new RunBuilder().Run(3000, 440).Record(Planned(SessionType.Easy, 5, Run(5, Easy)));
        var assessment = SessionAssessment.Assess(activity);
        assessment.Completion.ShouldBe(SessionCompletion.ShorterThanPlanned);
        assessment.Execution.ShouldBe(SessionExecution.WithinGuide);
    }

    [Fact]
    public void Unstructured_sparse_or_ambiguous_evidence_does_not_turn_into_a_pass()
    {
        var unstructured = new RunBuilder().Run(5000, 440).Record();
        SessionAssessment.Assess(unstructured).ShouldBe(SessionAssessment.Unavailable(SessionPurpose.Unstructured));
        var planned = Planned(SessionType.Easy, 1, Run(1, Easy));
        var sparse = new RunBuilder().Add(new(TimeSpan.FromSeconds(440), 1000)).Record(planned);
        var result = SessionAssessment.Assess(sparse);
        result.Execution.ShouldBe(SessionExecution.NotAssessed);
        result.Confidence.ShouldBe(AssessmentConfidence.Unknown);
        var ambiguous = SessionAssessment.Assess(new RunBuilder().Run(1000, 440).Record(planned), allowWindows: false);
        ambiguous.Completion.ShouldBe(SessionCompletion.Unknown);
        ambiguous.Execution.ShouldBe(SessionExecution.NotAssessed);
    }

    [Fact]
    public void Missing_targets_and_short_isolated_efforts_remain_unassessed()
    {
        foreach (var step in new[] { new SessionStep(StepKind.Run, DistanceKm: 1), new(StepKind.Run, Duration: TimeSpan.FromSeconds(20), Pace: Work) })
        {
            var activity = new RunBuilder().Run(1000, 300).Record(Planned(SessionType.Tempo, 1, step));
            SessionAssessment.Assess(activity).Execution.ShouldBe(SessionExecution.NeedsRunnerCheck);
        }
    }

    [Fact]
    public void Missing_or_invalid_steps_cannot_turn_an_estimated_distance_into_recorded_prescribed_volume()
    {
        IReadOnlyList<SessionStep>[] prescriptions = [
            [],
            [new(StepKind.Run)],
            [new(StepKind.Run, DistanceKm: 0)],
            [new(StepKind.Run, DistanceKm: double.NaN)],
            [new(StepKind.Run, DistanceKm: 1, Duration: TimeSpan.FromMinutes(10))],
            [new(StepKind.Repeat, Times: 1000, Block: new SessionSteps([Run(1, Easy)]))],
        ];
        foreach (var steps in prescriptions)
        {
            var planned = Planned(SessionType.Easy, 1) with { Steps = steps };
            var activity = new RunBuilder().Run(5000, 440).Record(planned);
            var assessment = SessionAssessment.Assess(activity);
            assessment.Completion.ShouldBe(SessionCompletion.Unknown);
            assessment.Execution.ShouldBe(SessionExecution.NotAssessed);
            assessment.Confidence.ShouldBe(AssessmentConfidence.Unknown);
        }
    }
}
