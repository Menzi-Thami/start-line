using System.Text.Json;
using StartLine.Application.Features.Activities;
using StartLine.Domain.Activities;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Application.Tests.Features;

public sealed class SessionAssessmentDtoTests
{
    private static Activity Recorded(PlannedSessionMatch? planned)
    {
        var start = new DateTimeOffset(2026, 12, 5, 6, 0, 0, TimeSpan.Zero);
        var samples = Enumerable.Range(0, 3001).Select(i => new ActivitySample(TimeSpan.FromSeconds(i), i * 5000d / 3000)).ToList();
        return Activity.Record(Guid.NewGuid(), new(start, ActivityKind.Run, samples, DeviceTotals.None), new(2026, 12, 5),
            planned is null ? [] : [planned]);
    }

    [Fact]
    public void Reads_apply_the_current_purpose_policy_to_stored_evidence_without_mutating_it_or_coach_inputs()
    {
        var guide = new PaceRange(Pace.FromSecondsPerKilometre(400), Pace.FromSecondsPerKilometre(460));
        var planned = new PlannedSessionMatch("Synthetic plan", SessionType.Easy, "Easy", 5, 400, 460)
        {
            Steps = [new(StepKind.Run, DistanceKm: 5, Zone: PaceZone.Easy, Pace: guide)],
        };
        var activity = Recorded(planned);
        activity.ComparedWithPlan!.Pace.ShouldBe(PaceVerdict.Slower);
        var stored = JsonSerializer.Serialize(activity.WorkoutExecution);
        var detail = ActivityDto.From(activity, new Dictionary<double, TimeSpan>(), null);
        var summary = ActivitySummaryDto.From(activity);
        detail.SessionAssessment!.Execution.ShouldBe(SessionExecution.WithinGuide);
        summary.SessionAssessment!.Execution.ShouldBe(detail.SessionAssessment.Execution);
        detail.SessionAssessment.Confidence.ShouldBe(AssessmentConfidence.Estimated);
        detail.Plan!.Pace.ShouldBe(PaceVerdict.NoTarget);
        summary.Pace.ShouldBe(PaceVerdict.NoTarget);
        detail.Splits.ShouldAllBe(s => s.Fit == ZoneFit.Unscored);
        JsonSerializer.Serialize(activity.WorkoutExecution).ShouldBe(stored);
        activity.ComparedWithPlan.Pace.ShouldBe(PaceVerdict.Slower);
    }

    [Fact]
    public void Missing_structured_recording_detail_is_unknown_on_both_list_and_detail()
    {
        var planned = new PlannedSessionMatch("Synthetic plan", SessionType.Tempo, "Tempo", 5, 290, 310);
        var activity = Recorded(planned);
        activity.WorkoutExecution.ShouldBeNull();
        var detail = ActivityDto.From(activity, new Dictionary<double, TimeSpan>(), null);
        var summary = ActivitySummaryDto.From(activity);
        detail.SessionAssessment!.Execution.ShouldBe(SessionExecution.NotAssessed);
        detail.SessionAssessment.Confidence.ShouldBe(AssessmentConfidence.Unknown);
        summary.SessionAssessment!.Execution.ShouldBe(SessionExecution.NotAssessed);
        summary.Pace.ShouldBe(PaceVerdict.NoTarget);
    }

    [Fact]
    public void An_unstructured_run_keeps_recorded_statistics_without_a_prescription_success_or_failure()
    {
        var activity = Recorded(null);
        var detail = ActivityDto.From(activity, new Dictionary<double, TimeSpan>(), null);
        var summary = ActivitySummaryDto.From(activity);
        detail.Plan.ShouldBeNull();
        summary.Pace.ShouldBeNull();
        detail.DistanceKm.ShouldBe(5);
        detail.MovingSeconds.ShouldBe(3000);
        detail.PaceSecondsPerKm.ShouldBe(600);
        detail.SessionAssessment!.Purpose.ShouldBe(SessionPurpose.Unstructured);
        detail.SessionAssessment.Completion.ShouldBe(SessionCompletion.Unknown);
        detail.SessionAssessment.Execution.ShouldBe(SessionExecution.NotAssessed);
    }

    [Fact]
    public void The_list_and_the_run_page_give_the_same_rating_and_heart_rate_needs_consent()
    {
        var guide = new PaceRange(Pace.FromSecondsPerKilometre(400), Pace.FromSecondsPerKilometre(460));
        var planned = new PlannedSessionMatch("Synthetic plan", SessionType.Easy, "Easy", 5, 400, 460)
        {
            Steps = [new(StepKind.Run, DistanceKm: 5, Zone: PaceZone.Easy, Pace: guide)],
        };
        var start = new DateTimeOffset(2026, 12, 5, 6, 0, 0, TimeSpan.Zero);
        var samples = Enumerable.Range(0, 3001).Select(i => new ActivitySample(TimeSpan.FromSeconds(i), i * 5000d / 3000, HeartRate: 170)).ToList();
        var activity = Activity.Record(Guid.NewGuid(), new(start, ActivityKind.Run, samples, DeviceTotals.None), new(2026, 12, 5), [planned]);

        var shown = ActivityDto.From(activity, new Dictionary<double, TimeSpan>(), 196);
        shown.Rating!.Level.ShouldBe(RunRatingLevel.GoodRun);
        shown.Rating.Checks.ShouldContain(c => c.Kind == RunCheckKind.HeartRate && c.Result == RunCheckResult.Watch);
        ActivitySummaryDto.From(activity, null, 196).RatingLevel.ShouldBe(shown.Rating.Level);

        var hidden = ActivityDto.From(activity, new Dictionary<double, TimeSpan>(), 196, showHeartRate: false);
        hidden.Rating!.Level.ShouldBe(RunRatingLevel.NailedIt);
        hidden.Rating.Checks.ShouldNotContain(c => c.Kind == RunCheckKind.HeartRate || c.Kind == RunCheckKind.Steadiness);
        ActivitySummaryDto.From(activity, null, 196, showHeartRate: false).RatingLevel.ShouldBe(hidden.Rating.Level);
    }
}
