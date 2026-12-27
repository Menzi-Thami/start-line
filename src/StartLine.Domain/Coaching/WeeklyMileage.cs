using StartLine.Domain.Plans;

namespace StartLine.Domain.Coaching;

/// <summary>
/// Weekly distance that follows the runner. Up: a small step past the written week, once three strong weeks have earned it
/// and only as far as the race needs. Down: after two weeks well short of the plan, the build restarts from what was really
/// run instead of waiting for the runner to catch up. The generator's 10% limit, cutbacks and taper hold on top of both.
/// </summary>
public static class WeeklyMileage
{
    /// <summary>A step up is this much over last week: half of what the 10% rule would allow.</summary>
    public const double StepUp = 1.05;

    /// <summary>Less than this isn't worth changing a week for.</summary>
    public const double SmallestStepKm = 1;

    /// <summary>What the runner ran in a week, or null when any of it is unknown.</summary>
    /// <param name="extraKm">Runs outside the plan; a null is one with no distance given.</param>
    public static double? RanKm(IReadOnlyList<RunEvidence> week, IEnumerable<double?> extraKm)
    {
        ArgumentNullException.ThrowIfNull(week);
        ArgumentNullException.ThrowIfNull(extraKm);
        var extra = extraKm.ToList();
        return week.Count == 0 || extra.Any(km => km is null) || week.Any(e => !e.IsKnown || (e.CheckIn?.DistanceUnreported == true && e.RecordedKm is null))
            ? null
            : Math.Round(week.Sum(WeeklyCoach.KmRun) + extra.Sum(km => km!.Value), 1);
    }

    /// <summary>The week's new distance as a step up, or null when the plan already grows enough or the race needs no more.</summary>
    public static double? Up(double writtenKm, double lastWeekKm, double mostKm)
    {
        var km = Math.Round(Math.Min(lastWeekKm * StepUp, mostKm), 1);
        return km >= writtenKm + SmallestStepKm ? km : null;
    }

    /// <summary>Where the build restarts after two short weeks: their average, when that's below what the plan holds at.</summary>
    public static double? Down(double? ranLastWeek, double? ranWeekBefore, double lastWeekPlannedKm) =>
        ranLastWeek is { } last && ranWeekBefore is { } before && Math.Round((last + before) / 2, 1) is var km && km > 0 && km <= lastWeekPlannedKm - SmallestStepKm
            ? km
            : null;
}
