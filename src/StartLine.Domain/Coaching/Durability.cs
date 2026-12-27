using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Coaching;

/// <param name="LongRuns">Long runs finished as planned inside the window.</param>
/// <param name="LongestKm">The longest of them, by what was run; 0 without any.</param>
public sealed record DurabilityRead(EnduranceStatus Status, int LongRuns, double LongestKm);

/// <summary>
/// How well a runner holds up late in a long run, which speed over a short distance never shows. Read only from what the
/// coach may keep for good (<see cref="CoachEvidence"/>): how long runs felt, whether they were finished, and, on an
/// uploaded easy one, whether heart rate drifted or the pace fell away. Pace counts
/// on its own because heart rate can drop as a runner fades. Every threshold is a named constant with a test.
/// </summary>
public static class Durability
{
    /// <summary>Long runs this recent count: enough to see past an easier week.</summary>
    public const int WindowWeeks = 6;

    /// <summary>Fewer finished long runs than this says nothing either way.</summary>
    public const int RunsToJudge = 2;

    /// <summary>This many of the last three long runs falling apart is fading. One bad day isn't.</summary>
    public const int FadingRuns = 2;

    /// <summary>An easy long run whose second half or final third is this much slower faded.</summary>
    public const double FadedPercent = 5;

    /// <summary>Durable needs a long run of at least this share of the race, up to <see cref="LongEnoughKm"/>.</summary>
    public const double ShareOfRace = 0.6;
    public const double LongEnoughKm = 26;

    /// <summary>Finished means at least this share of the planned distance.</summary>
    public const double FinishedShare = 0.9;

    /// <summary>The long run that shows durability for a race this long.</summary>
    public static double LongEnoughFor(double raceKm) => Math.Min(LongEnoughKm, raceKm * ShareOfRace);

    /// <summary>Whether durability can decide a goal at this distance: the shorter the race, the less it does.</summary>
    public static bool Matters(DistanceCategory category) => category is not (DistanceCategory.FiveK or DistanceCategory.TenK);

    public static DurabilityRead Read(Distance race, IEnumerable<RunEvidence> longRuns)
    {
        ArgumentNullException.ThrowIfNull(race);
        ArgumentNullException.ThrowIfNull(longRuns);
        var known = longRuns.Where(e => WeeklyAssessments.IsLong(e.Session.Type) && e.IsKnown && e.CheckIn?.Status != CheckInStatus.Skipped)
            .OrderBy(e => e.Session.Date).ToList();
        var finished = known.Where(Finished).ToList();
        var longest = finished.Select(e => WeeklyCoach.KmRun(e)).DefaultIfEmpty(0).Max();
        var recent = known.TakeLast(3).ToList();

        var status = known.Count < RunsToJudge ? EnduranceStatus.Unknown
            : recent.Count(FellApart) >= FadingRuns ? EnduranceStatus.Fading
            : finished.Count >= RunsToJudge && longest >= LongEnoughFor(race.Kilometres)
                && recent.TakeLast(RunsToJudge).All(e => Finished(e) && !FellApart(e) && HeldUp(e)) ? EnduranceStatus.Durable
            : EnduranceStatus.Building;
        return new(status, finished.Count, Math.Round(longest, 1));
    }

    private static bool Finished(RunEvidence e) =>
        e.CheckIn?.Status is not (CheckInStatus.CutShort or CheckInStatus.SwappedForEasy)
        && (e.CheckIn?.DistanceUnreported != true || e.RecordedKm is not null)
        && WeeklyCoach.KmRun(e) >= e.Session.DistanceKm * FinishedShare;

    private static bool FellApart(RunEvidence e) =>
        e.CheckIn?.Status == CheckInStatus.CutShort || WeeklyCoach.FeltHarder(e)
        // Pace and heart rate only say this about an easy run: a planned fast finish moves both on purpose.
        || (e.Session.Type == SessionType.LongRun && (e.HeartRateDriftPercent > WeeklyCoach.HighDriftPercent || e.LateFadePercent > FadedPercent));

    /// <summary>Something measured or said that it went well. A plain tick shows the distance was run, not how.</summary>
    private static bool HeldUp(RunEvidence e) => e.CheckIn?.Effort is not null || e.HeartRateDriftPercent is not null || e.LateFadePercent is not null;
}
