using StartLine.Domain.Plans;

namespace StartLine.Domain.Activities;

public enum RunRatingLevel { NailedIt, GoodRun, OffPlan, NotRated }
public enum RunCheckKind { Distance, Pace, HeartRate, Steadiness }
public enum RunCheckResult { Good, Watch }

/// <summary>One thing the rating looked at, with the numbers behind it. The client puts it into words.</summary>
/// <param name="Observed">Km, seconds per km, beats per minute or percent, by <paramref name="Kind"/>.</param>
/// <param name="From">The low end of what was asked: a pace's fastest edge.</param>
/// <param name="To">The high end: the planned km, a pace's slowest edge, the heart-rate limit or the drift allowed.</param>
/// <param name="Parts">For pace: how many parts of the session were compared.</param>
/// <param name="PartsGood">For pace: how many of them were on target.</param>
public sealed record RunCheck(RunCheckKind Kind, RunCheckResult Result, double? Observed, double? From, double? To,
    int? Parts = null, int? PartsGood = null);

/// <summary>
/// How a run went against what its session was for, from checks the runner can see: every check good is
/// <see cref="RunRatingLevel.NailedIt"/>, one to watch is <see cref="RunRatingLevel.GoodRun"/>, more is
/// <see cref="RunRatingLevel.OffPlan"/>. A check without evidence is left out, never failed, and distance alone doesn't
/// make a rating. How hard the run felt is the runner's own answer, kept separately. Worked out on read, never stored.
/// </summary>
public sealed record RunRating(RunRatingLevel Level, IReadOnlyList<RunCheck> Checks)
{
    /// <summary>Under this share of the planned distance, the run wasn't the session, however well it was paced.</summary>
    public const double FarShortShare = 0.75;

    private static readonly RunRating None = new(RunRatingLevel.NotRated, []);

    /// <param name="assessment">The same assessment the runner is shown, so an ambiguous day is never rated.</param>
    /// <param name="maxHeartRate">The runner's own setting. Null: heart rate isn't checked, because Taperday doesn't guess it.</param>
    /// <param name="useHeartRate">False when the runner hasn't agreed to Taperday keeping heart rate.</param>
    public static RunRating Rate(Activity run, SessionAssessment assessment, int? maxHeartRate, bool useHeartRate = true)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(assessment);
        if (run.PlannedSession is not { } planned || assessment.Alignment == AssessmentAlignment.Unavailable
            || assessment.Purpose is SessionPurpose.Race or SessionPurpose.Unstructured)
        {
            return None;
        }

        var easy = assessment.Purpose is SessionPurpose.Easy or SessionPurpose.EasyWithStrides;
        // A long run with faster sections is meant to raise the heart rate, so only an easy one is held to a limit.
        var easyLong = assessment.Purpose == SessionPurpose.LongRun && assessment.Stages.All(s => s.Purpose != StagePurpose.Work);
        var checks = new List<RunCheck>();

        if (assessment.Completion != SessionCompletion.Unknown)
        {
            var tooFar = (easy || easyLong) && RunReview.DistanceFitOf(planned.DistanceKm, run.DistanceKm) == DistanceFit.LongerThanPlanned;
            checks.Add(new(RunCheckKind.Distance,
                assessment.Completion == SessionCompletion.ShorterThanPlanned || tooFar ? RunCheckResult.Watch : RunCheckResult.Good,
                Math.Round(run.DistanceKm, 2), null, planned.DistanceKm));
        }

        if (PaceCheck(planned, assessment) is { } pace) checks.Add(pace);

        if (useHeartRate && maxHeartRate is { } max && run.AverageHeartRate is { } average && (easy || easyLong))
        {
            var limit = easy ? HeartRateZones.EasyLimit(max) : HeartRateZones.LongRunLimit(max);
            checks.Add(new(RunCheckKind.HeartRate, average <= limit ? RunCheckResult.Good : RunCheckResult.Watch, average, null, limit));
        }

        if (useHeartRate && easyLong && run.Review().HeartRateDriftPercent is { } drift)
        {
            checks.Add(new(RunCheckKind.Steadiness, drift <= HeartRateZones.NotableDriftPercent ? RunCheckResult.Good : RunCheckResult.Watch,
                Math.Round(drift, 1), null, HeartRateZones.NotableDriftPercent));
        }

        if (!checks.Any(c => c.Kind is RunCheckKind.Pace or RunCheckKind.HeartRate)) return new(RunRatingLevel.NotRated, checks);

        var farShort = assessment.Completion == SessionCompletion.ShorterThanPlanned && run.DistanceKm < planned.DistanceKm * FarShortShare;
        return new(farShort ? RunRatingLevel.OffPlan : checks.Count(c => c.Result == RunCheckResult.Watch) switch
        {
            0 => RunRatingLevel.NailedIt,
            1 => RunRatingLevel.GoodRun,
            _ => RunRatingLevel.OffPlan,
        }, checks);
    }

    /// <summary>Every part that has a pace to hold. If any of the work couldn't be compared, the pace isn't checked at all.</summary>
    private static RunCheck? PaceCheck(PlannedSessionMatch planned, SessionAssessment assessment)
    {
        var compared = assessment.Stages.Where(s => s.Observation is StageObservation.WithinGuide or StageObservation.AboveEasyGuide
            or StageObservation.FasterThanGuide or StageObservation.SlowerThanGuide).ToList();
        if (compared.Count == 0 || assessment.Stages.Any(s => s.Purpose == StagePurpose.Work && !compared.Contains(s))) return null;

        // Beating the target is the point of a time trial, not a mistake.
        var trial = planned.Title.Contains("time trial", StringComparison.OrdinalIgnoreCase);
        var good = compared.Count(s => s.Observation == StageObservation.WithinGuide || trial && s.Observation == StageObservation.FasterThanGuide);
        return new(RunCheckKind.Pace, good == compared.Count ? RunCheckResult.Good : RunCheckResult.Watch,
            assessment.ObservedPaceSecondsPerKm, assessment.GuideFastestSecondsPerKm, assessment.GuideSlowestSecondsPerKm, compared.Count, good);
    }
}
