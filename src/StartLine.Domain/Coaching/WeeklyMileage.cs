using StartLine.Domain.Plans;

namespace StartLine.Domain.Coaching;

/// <summary>
/// Weekly distance that follows the runner. Up: a small step past the written week, once three strong weeks have earned it
/// and only as far as the race needs. Down: after two weeks well short of the plan, the build restarts from what was really
/// run instead of waiting for the runner to catch up. The generator's 10% limit, cutbacks and taper hold on top of both.
/// </summary>
public static class WeeklyMileage
{
    /// <summary>A step up over last week, by how the runner is doing: small until they've shown they can take more.</summary>
    public const double SmallStep = 1.03;
    public const double UsualStep = 1.05;
    public const double StrongStep = 1.08;
    public const double LargestStep = 1.10;

    /// <summary>Strong weeks in a row before a step can be bigger than usual, and before it can be the largest.</summary>
    public const int WeeksForAStrongStep = 5;
    public const int WeeksForTheLargestStep = 6;

    /// <summary>A week that was too much, or a tired runner, eases the next one by this much. A second one eases by 20%, as pain does.</summary>
    public const double EasedShare = 0.9;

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

    /// <summary>
    /// How big a step this runner has earned. Long runs that fall apart keep it small. More strong weeks in a row, with long
    /// runs that hold up, make it bigger; the largest is only for experienced runners. New runners never take more than the usual one.
    /// </summary>
    public static double StepFor(int strongWeeks, EnduranceStatus durability, Experience experience, DistanceCategory category)
    {
        var enduranceMatters = Durability.Matters(category);
        if (durability == EnduranceStatus.Fading) return SmallStep;
        if (experience == Experience.New || strongWeeks < WeeksForAStrongStep || (enduranceMatters && durability == EnduranceStatus.Unknown)) return UsualStep;
        return experience == Experience.Experienced && strongWeeks >= WeeksForTheLargestStep && (!enduranceMatters || durability == EnduranceStatus.Durable)
            ? LargestStep
            : StrongStep;
    }

    /// <summary>A lighter week for a runner last week was too much for, or null when a lighter one is already planned.</summary>
    public static double? Eased(PlanWeek target, PlanWeek reviewed)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(reviewed);
        if (target.IsCutback || target.Phase is TrainingPhase.Taper or TrainingPhase.RaceWeek) return null;
        var from = reviewed.IsCutback ? target.PlannedKm : Math.Min(target.PlannedKm, reviewed.PlannedKm);
        return Math.Round(from * EasedShare, 1);
    }

    /// <summary>The week's new distance as a step up, or null when the plan already grows enough or the race needs no more.</summary>
    public static double? Up(double writtenKm, double lastWeekKm, double mostKm, double step = UsualStep)
    {
        var km = Math.Round(Math.Min(lastWeekKm * step, mostKm), 1);
        return km >= writtenKm + SmallestStepKm ? km : null;
    }

    /// <summary>Where the build restarts after two short weeks: their average, when that's below what the plan holds at.</summary>
    public static double? Down(double? ranLastWeek, double? ranWeekBefore, double lastWeekPlannedKm) =>
        ranLastWeek is { } last && ranWeekBefore is { } before && Math.Round((last + before) / 2, 1) is var km && km > 0 && km <= lastWeekPlannedKm - SmallestStepKm
            ? km
            : null;
}
