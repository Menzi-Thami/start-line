using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Coaching;

/// <summary>
/// A private race-time estimate from explicitly recorded hard results. The range is a conservative heuristic,
/// not a statistical confidence interval, and the goal is only compared with it after the estimate is made.
/// </summary>
public sealed record PrivateTrainingOutlook(
    string Status,
    GoalVerdict GoalVerdict,
    int GoalSeconds,
    int? LowerSeconds,
    int? UpperSeconds,
    int? CentralSeconds,
    string Confidence,
    int EvidenceCount,
    DateOnly? LatestResultDate,
    string Summary,
    IReadOnlyList<string> Reasons)
{
    /// <summary>Race-specific evidence guidance; it never changes a workout or the estimate's eligibility rules.</summary>
    public string EvidenceRequirement { get; init; } = "";
    public bool ProjectionOnly { get; init; }
    public bool ReviewSlowerGoal { get; init; }

    public const int EvidenceWindowDays = 42;
    public const int MinimumHardEffort = 8;
    public const int MaximumEffort = 10;
    public const double MinimumResultKm = 3;
    public const double MinimumRaceKm = 5;
    public const double MaximumRaceKm = 42.195;
    public const double MaximumUltraKm = 100;
    public const double UltraTolerance = 0.02;

    public static bool ComparableUltra(double measured, double target) =>
        target is > MaximumRaceKm and <= MaximumUltraKm && measured > MaximumRaceKm
        && Math.Abs(measured - target) <= target * UltraTolerance;
    public const double MaximumDistanceRatio = 8.5;
    public const double DistanceMarginScaleRatio = 4.25;
    public const double MinimumSecondsPerKm = 120;
    public const double MaximumSecondsPerKm = 1200;
    public const int MaximumForecastSeconds = 24 * 60 * 60;
    public const int RecentDays = 14;
    public const double ModerateDistanceRatio = 2.25;
    public const double ConflictingPredictionShare = 0.08;
    public const double SingleResultMargin = 0.12;
    public const double MultipleResultMargin = 0.08;
    public const double MaximumAgeMargin = 0.06;
    public const double MaximumDistanceMargin = 0.08;
    public const double MaximumConflictMargin = 0.25;
    public const double MaximumRelativeMargin = 0.5;
    public const double ObservationMargin = 0.03;

    private const string EvidenceRule = "Elapsed times from races, hard results you confirm and sustained hard efforts found in your recordings inform speed; goals, easy-run pace and provider moving-time averages do not establish race fitness.";
    private const string RangeRule = "This is a heuristic range, not a statistical confidence interval or a promise of race-day performance. Conditions, course and endurance can change the outcome.";

    public static PrivateTrainingOutlook Assess(double raceKm, int goalSeconds, DateOnly today,
        IReadOnlyList<PrivateBenchmarkResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        return AssessObservations(raceKm, goalSeconds, today, results.Select(result => result is null ? null! :
            new PrivateOutlookObservation(result.Id, result.Date, result.DistanceKm, result.ElapsedSeconds, result.Effort, result.Kind)).ToList());
    }

    public static PrivateTrainingOutlook AssessObservations(double raceKm, int goalSeconds, DateOnly today,
        IReadOnlyList<PrivateOutlookObservation> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        if (!double.IsFinite(raceKm) || raceKm < MinimumRaceKm || raceKm > MaximumUltraKm)
        {
            return Insufficient(goalSeconds,
                [EvidenceRule, "Race-time estimates currently support distances from 5 to 100 km."], "Race-time estimates currently support distances from 5 to 100 km.");
        }

        var minimumKm = Math.Ceiling(Math.Max(MinimumResultKm, raceKm / MaximumDistanceRatio) * 10) / 10;
        var requirement = FormattableString.Invariant($"Use an elapsed-time result of at least {minimumKm:0.#} km from the last {EvidenceWindowDays} days, from a declared race, a time trial in your plan or an effort rated 8–10/10. Taperday looks for one in your recordings, so nothing needs marking. Easy runs and individual interval repetitions are not race results.");
        var ultra = raceKm > MaximumRaceKm;
        if (ultra)
            requirement = FormattableString.Invariant($"For {raceKm:0.##} km, use a recent race or confirmed hard effort within 2% of that distance from the last {EvidenceWindowDays} days. Shorter workouts still count towards training.");
        var predictions = new List<Prediction>();
        var rejectedReasons = new HashSet<string>(StringComparer.Ordinal);
        var seenIds = new HashSet<Guid>();
        var seenMeasurements = new HashSet<(DateOnly Date, double DistanceKm, int ElapsedSeconds)>();

        foreach (var result in results)
        {
            var rejection = RejectionReason(result, raceKm, today);
            if (rejection is not null)
            {
                rejectedReasons.Add(rejection);
                continue;
            }

            if ((result.Id != Guid.Empty && !seenIds.Add(result.Id))
                || !seenMeasurements.Add((result.Date, result.DistanceKm, result.ElapsedSeconds)))
            {
                rejectedReasons.Add("Repeated copies of the same result count once.");
                continue;
            }

            // A near-distance ultra is a reference result. Never extrapolate short-distance speed to an ultra.
            var seconds = ultra ? result.ElapsedSeconds : RaceTimePredictor.Predict(Distance.FromKilometres(result.DistanceKm),
                TimeSpan.FromSeconds(result.ElapsedSeconds), Distance.FromKilometres(raceKm)).TotalSeconds;
            if (!double.IsFinite(seconds) || seconds < 1 || seconds > MaximumForecastSeconds)
            {
                rejectedReasons.Add("A result outside safe race-time bounds was ignored.");
                continue;
            }

            predictions.Add(new Prediction(result.Date, seconds,
                Math.Max(raceKm / result.DistanceKm, result.DistanceKm / raceKm),
                today.DayNumber - result.Date.DayNumber <= RecentDays ? 3 : today.DayNumber - result.Date.DayNumber <= RecentDays * 2 ? 2 : 1, result.Detected));
        }

        if (predictions.Count == 0)
        {
            return Insufficient(goalSeconds, [EvidenceRule, .. rejectedReasons,
                requirement], requirement);
        }

        var ordered = predictions.Select(p => p.Seconds).Order().ToArray();
        var weighted = predictions.OrderBy(p => p.Seconds).ToArray();
        var halfWeight = weighted.Sum(p => p.Weight) / 2d;
        var cumulative = 0;
        var central = weighted[^1].Seconds;
        for (var i = 0; i < weighted.Length; i++)
        {
            cumulative += weighted[i].Weight;
            if (cumulative < halfWeight) continue;
            central = cumulative == halfWeight && i + 1 < weighted.Length
                ? (weighted[i].Seconds + weighted[i + 1].Seconds) / 2 : weighted[i].Seconds;
            break;
        }
        var latest = predictions.Max(p => p.Date);
        var averageAge = predictions.Sum(p => (today.DayNumber - p.Date.DayNumber) * p.Weight) / (double)predictions.Sum(p => p.Weight);
        var largestDistanceRatio = predictions.Max(p => p.DistanceRatio);
        var spread = (ordered[^1] - ordered[0]) / central;
        var conflicting = spread > ConflictingPredictionShare;
        var margin = Math.Min(MaximumRelativeMargin,
            (predictions.Count == 1 ? SingleResultMargin : MultipleResultMargin)
            + MaximumAgeMargin * averageAge / EvidenceWindowDays
            + MaximumDistanceMargin * (largestDistanceRatio - 1) / (DistanceMarginScaleRatio - 1)
            + Math.Min(MaximumConflictMargin, spread / 2));

        // Include every accepted prediction as well as the median's uncertainty, so a slower result is not hidden.
        var lower = Math.Floor(Math.Min(central * (1 - margin), ordered[0] * (1 - ObservationMargin)));
        var upper = Math.Ceiling(Math.Max(central * (1 + margin), ordered[^1] * (1 + ObservationMargin)));
        if (!double.IsFinite(lower) || !double.IsFinite(upper) || lower < 1 || upper > int.MaxValue)
        {
            return Insufficient(goalSeconds, [EvidenceRule, "The available results do not form a safely bounded race-time estimate."], requirement);
        }

        var centralSeconds = (int)Math.Round(central, MidpointRounding.AwayFromZero);
        var lowerSeconds = (int)lower;
        var upperSeconds = (int)upper;
        var allDetected = predictions.All(p => p.Detected);
        var moderate = !ultra && !allDetected && predictions.Select(p => p.Date).Distinct().Count() >= 2
            && averageAge <= RecentDays && largestDistanceRatio <= ModerateDistanceRatio && !conflicting;
        var verdict = CompareGoal(goalSeconds, lowerSeconds, centralSeconds, upperSeconds);
        var reasons = new List<string>
        {
            EvidenceRule,
            $"The estimate uses {predictions.Count} recent timed result{(predictions.Count == 1 ? "" : "s")}; its centre is a median of their distance-adjusted times, weighted towards more recent results.",
            RangeRule,
            "A result's age widens uncertainty; it does not automatically make your estimated fitness slower."
        };
        if (predictions.Count == 1)
        {
            reasons.Add("One result gives limited evidence, so confidence is low and the range is wider.");
        }
        if (ultra)
        {
            verdict = GoalVerdict.NotAssessed;
            reasons.Add("The ultra estimate uses elapsed times from comparable distances. Terrain, stops and conditions can vary widely, so confidence stays low.");
        }
        if (allDetected)
        {
            reasons.Add("Taperday found these efforts itself. They show what you can already do, not that you gave everything, so confidence stays low.");
        }
        if (averageAge > RecentDays)
        {
            reasons.Add("Older results give less certainty about current fitness.");
        }
        if (largestDistanceRatio > ModerateDistanceRatio)
        {
            reasons.Add("Projecting across a large distance difference adds uncertainty about endurance.");
        }
        if (conflicting)
        {
            reasons.Add("The results point to different race times; the range includes that disagreement and confidence stays low.");
        }
        if (goalSeconds <= 0)
        {
            reasons.Add("Add a positive goal time to compare it with the estimate.");
        }
        reasons.AddRange(rejectedReasons);

        return new PrivateTrainingOutlook("Estimate", verdict, goalSeconds, lowerSeconds, upperSeconds, centralSeconds,
            moderate ? "Moderate" : "Low", predictions.Count, latest,
            "Your recent hard results suggest this range for current race fitness. Your goal is a comparison, not an input to the estimate.",
            reasons.AsReadOnly())
        { EvidenceRequirement = requirement, ProjectionOnly = ultra || largestDistanceRatio > DistanceMarginScaleRatio };
    }

    /// <summary>
    /// How another finish time compares with this estimate, by the same rule as the plan's own goal. Not assessed when the
    /// training on record is too thin to judge any goal.
    /// </summary>
    public GoalVerdict VerdictOn(TimeSpan? finish) => finish is { } time && Status == "Estimate" && !ProjectionOnly
        && LowerSeconds is { } lower && CentralSeconds is { } central && UpperSeconds is { } upper
        ? CompareGoal((int)time.TotalSeconds, lower, central, upper) : GoalVerdict.NotAssessed;

    /// <summary>Whether a result over this distance can say anything about a race over that one.</summary>
    public static bool CanProject(double resultKm, double raceKm) => raceKm is >= MinimumRaceKm and <= MaximumRaceKm
        && resultKm is >= MinimumResultKm and <= MaximumRaceKm && Math.Max(raceKm / resultKm, resultKm / raceKm) <= MaximumDistanceRatio;

    private static string? RejectionReason(PrivateOutlookObservation? result, double raceKm, DateOnly today)
    {
        if (result is null || !Enum.IsDefined(result.Kind)
            || !double.IsFinite(result.DistanceKm) || result.DistanceKm < MinimumResultKm
            || result.ElapsedSeconds <= 0 || (result.DistanceKm > MaximumRaceKm && !ComparableUltra(result.DistanceKm, raceKm))
            || !(result.Effort is >= MinimumHardEffort and <= MaximumEffort
                || result.Effort is null && (result.Detected || result.Trial || result.DeclaredRace && result.Kind == PrivateBenchmarkKind.Race)))
        {
            return "Invalid, easy or unmeasured results were ignored; a hard elapsed-time measurement is required.";
        }

        if (raceKm > MaximumRaceKm && (result.Detected || !ComparableUltra(result.DistanceKm, raceKm)))
            return "Ultra estimates need a comparable full-distance result.";

        var age = today.DayNumber - result.Date.DayNumber;
        if (age < 0 || age > EvidenceWindowDays)
        {
            return "Future results and results older than 42 days were ignored.";
        }

        var pace = result.ElapsedSeconds / result.DistanceKm;
        if (!double.IsFinite(pace) || pace < MinimumSecondsPerKm || pace > MaximumSecondsPerKm)
        {
            return "Results with implausible elapsed time for their distance were ignored.";
        }

        var ratio = Math.Max(raceKm / result.DistanceKm, result.DistanceKm / raceKm);
        return ratio > MaximumDistanceRatio
            ? "Results too far from the race distance were ignored; a marathon needs roughly 5 km or longer even for a low-confidence speed projection."
            : null;
    }

    private static GoalVerdict CompareGoal(int goal, int lower, int central, int upper) => goal <= 0
        ? GoalVerdict.NotAssessed
        : goal < lower ? GoalVerdict.AtRisk
        : goal < central ? GoalVerdict.Stretch
        : goal <= upper ? GoalVerdict.OnTrack
        : GoalVerdict.AheadOfGoal;

    private static PrivateTrainingOutlook Insufficient(int goalSeconds, IReadOnlyList<string> reasons, string requirement) =>
        new("InsufficientEvidence", GoalVerdict.NotAssessed, goalSeconds, null, null, null, "Unknown", 0, null,
            "No current race-time estimate yet.", reasons)
        { EvidenceRequirement = requirement };

    private sealed record Prediction(DateOnly Date, double Seconds, double DistanceRatio, int Weight, bool Detected);
}
