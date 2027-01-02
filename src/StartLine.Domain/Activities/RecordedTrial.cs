using StartLine.Domain.Coaching;

namespace StartLine.Domain.Activities;

/// <summary>
/// The time over a trial's distance inside a run, wherever it starts. One rule for the run's own page and for the coach, so
/// they time it the same way. The clock never stops during the stretch, so a rest inside it counts.
/// </summary>
internal static class RecordedTrial
{
    public const double ShortestMetres = 1000;

    /// <summary>Results over the usual race distances are kept with a run. One this close to the trial's distance measures it.</summary>
    private const double NearDistanceShare = 0.005;

    /// <summary>How close a run's own fast stretch has to be to the trial's distance to be the trial.</summary>
    private const double StretchFrom = 0.97, StretchTo = 1.03;

    /// <summary>Null when the run doesn't cover the distance, can't be trusted to, or was no quicker than <paramref name="slowestPace"/>.</summary>
    /// <param name="slowestPace">Seconds per km. Anything slower wasn't a time trial. 0 when there's nothing to compare with.</param>
    public static double? Seconds(Activity run, double km, double slowestPace) =>
        // A treadmill's distance is the watch's guess, and an impossible kilometre means the GPS jumped.
        run.Kind != ActivityKind.TreadmillRun && !run.Splits.Any(s => s.DistanceMetres >= 500
            && s.MovingTime.TotalSeconds * 1000 / s.DistanceMetres < PrivateTrainingOutlook.MinimumSecondsPerKm)
        && Over(run, km) is { } seconds && Quicker(seconds, km, slowestPace) ? seconds : null;

    public static bool Quicker(double seconds, double km, double slowestPace) =>
        seconds / km is >= PrivateTrainingOutlook.MinimumSecondsPerKm and var pace && (slowestPace <= 0 || pace < slowestPace);

    /// <summary>Only makes up the few metres a watch reads short; a longer run's time stays as it was.</summary>
    public static double Whole(double seconds, double recordedKm, double km) => recordedKm < km ? seconds * km / recordedKm : seconds;

    private static double? Over(Activity run, double km) =>
        run.BestEfforts.Where(e => Math.Abs(e.DistanceMetres / 1000 - km) <= km * NearDistanceShare).OrderBy(e => Math.Abs(e.DistanceMetres / 1000 - km)).FirstOrDefault() is { } near
            ? near.Elapsed.TotalSeconds * (km * 1000) / near.DistanceMetres
        : run.DistanceKm >= km * PlannedTimeTrial.WholeDistanceShare && run.DistanceKm <= km * PlannedTimeTrial.TypedDistanceShare
            ? Whole(run.ElapsedTime.TotalSeconds, run.DistanceKm, km)
        : Stretch(run.PaceBlocks ?? [], km) ?? Stretch(PaceBlocks.JoinBriefBreaks(run), km);

    /// <summary>For a distance without a kept result, such as 8 km with a warm-up: the faster stretch of the run that is as long as the trial.</summary>
    private static double? Stretch(IReadOnlyList<PaceBlock> blocks, double km)
    {
        double? best = null;
        var (metres, seconds) = (0d, 0d);
        foreach (var block in blocks)
        {
            (metres, seconds) = block.Faster ? (metres + block.Metres, seconds + block.Seconds) : (0, 0);
            if (metres >= km * 1000 * StretchFrom && metres <= km * 1000 * StretchTo && (best is null || seconds * km * 1000 / metres < best)) best = seconds * km * 1000 / metres;
        }

        return best;
    }
}
