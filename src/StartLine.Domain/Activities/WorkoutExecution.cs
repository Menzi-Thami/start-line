using StartLine.Domain.Plans;

namespace StartLine.Domain.Activities;

/// <summary>Observed prescription windows, aligned to recording start; not a runner's completion answer.</summary>
public sealed record WorkoutExecution(IReadOnlyList<StageExecution> Stages)
{
    public const int MaximumSampleGapSeconds = 15;

    /// <summary>Over a longer gap, moving no further than this (and no faster than standing still) means the watch was paused. Anything more is missing running.</summary>
    public const int MaximumPausedMetres = 20;

    /// <summary>How long after a paused recovery to look at, and how much slower than the next work is still recovering.</summary>
    public const int AfterPauseSeconds = 30;
    public const double StillRecoveringRatio = 1.15;
    public const int MaximumInitialSeconds = 5;
    public const int MaximumInitialMetres = 20;
    public const int PaceWindowSeconds = 10;
    public const int MaximumStages = 200;

    public static WorkoutExecution? Assess(IReadOnlyList<ActivitySample> samples, IReadOnlyList<SessionStep> prescription)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(prescription);
        var ordered = samples.OrderBy(sample => sample.Elapsed).ToArray();
        if (ordered.Length < 3 || ordered.Any(sample => !double.IsFinite(sample.DistanceMetres) || sample.DistanceMetres < 0 || sample.Elapsed < TimeSpan.Zero))
        {
            return null;
        }

        if (ordered[0].Elapsed.TotalSeconds > MaximumInitialSeconds || ordered[0].DistanceMetres > MaximumInitialMetres)
        {
            return null;
        }

        var pauses = new List<(double From, double To)>();
        for (var i = 1; i < ordered.Length; i++)
        {
            var seconds = (ordered[i].Elapsed - ordered[i - 1].Elapsed).TotalSeconds;
            var metres = ordered[i].DistanceMetres - ordered[i - 1].DistanceMetres;
            if (seconds <= 0 || seconds > MaximumSampleGapSeconds && !IsPause(metres, seconds) || metres < -5 || metres / seconds > 12)
            {
                return null;
            }

            if (seconds > MaximumSampleGapSeconds) pauses.Add(((ordered[i - 1].Elapsed - ordered[0].Elapsed).TotalSeconds, (ordered[i].Elapsed - ordered[0].Elapsed).TotalSeconds));
        }

        var steps = new List<SessionStep>();
        if (!Expand(prescription, steps, 0) || steps.Count == 0)
        {
            return null;
        }

        var track = Track.From(ordered);
        var cursor = 0d;
        var elapsedCursor = 0d;
        var stages = new List<StageExecution>();
        foreach (var (step, next) in steps.Zip(steps.Skip(1).Append(null)))
        {
            var timedRecovery = step.Kind == StepKind.Recover && step.Duration is not null;
            // Pausing a few metres before the work's distance is up still ends it there: the recovery began with the pause.
            if (timedRecovery && pauses.Where(p => p.To <= elapsedCursor && cursor - track.MetresAtElapsedSeconds(p.From) <= MaximumPausedMetres).ToList() is [.., var early])
                (cursor, elapsedCursor) = (track.MetresAtElapsedSeconds(early.From), early.From);
            var start = cursor;
            var startMoving = track.MovingSecondsAt(start);
            var requestedEnd = step.DistanceKm is { } km ? start + km * 1000
                : timedRecovery ? track.MetresAtElapsedSeconds(elapsedCursor + step.Duration!.Value.TotalSeconds)
                : track.MetresAtMovingSeconds(startMoving + step.Duration!.Value.TotalSeconds);
            cursor = Math.Min(track.TotalMetres, requestedEnd);
            var moving = Math.Max(0, track.MovingSecondsAt(cursor) - startMoving);
            var endElapsed = timedRecovery ? Math.Min(track.ElapsedSeconds, elapsedCursor + step.Duration!.Value.TotalSeconds)
                : cursor > start ? track.FirstElapsedAt(cursor) : elapsedCursor;
            if (timedRecovery && pauses.Count > 0 && !LinesUp(track, pauses, elapsedCursor, endElapsed, next, stages.LastOrDefault(s => s.Kind == StepKind.Run)?.PaceSecondsPerKm)) return null;
            var elapsed = Math.Max(0, endElapsed - elapsedCursor);
            var observedSeconds = timedRecovery ? elapsed : moving;
            var coverage = step.DistanceKm is { } distance ? (cursor - start) / (distance * 1000)
                : observedSeconds / step.Duration!.Value.TotalSeconds;
            var pace = cursor > start && moving > 0 ? moving * 1000 / (cursor - start) : (double?)null;
            var fastest = step.Pace?.Fastest.SecondsPerKilometre;
            var slowest = step.Pace?.Slowest.SecondsPerKilometre;
            double? inTarget = null;
            if (fastest is { } fast && slowest is { } slow && moving >= PaceWindowSeconds)
            {
                var windows = 0;
                var matched = 0;
                for (var t = startMoving; t + PaceWindowSeconds <= startMoving + moving; t += PaceWindowSeconds)
                {
                    var metres = track.MetresAtMovingSeconds(t + PaceWindowSeconds) - track.MetresAtMovingSeconds(t);
                    if (metres <= 0) continue;
                    windows++;
                    var windowPace = PaceWindowSeconds * 1000 / metres;
                    if (windowPace >= fast - Math.Max(5, fast * .05) && windowPace <= slow + Math.Max(5, slow * .05)) matched++;
                }

                if (windows > 0) inTarget = (double)matched / windows;
            }

            stages.Add(new StageExecution(stages.Count + 1, step.Kind,
                step.DistanceKm is { } plannedKm ? plannedKm * 1000 : null, step.Duration?.TotalSeconds,
                Math.Round(cursor - start, 1), Math.Round(moving, 1), Math.Round(elapsed, 1), Math.Round(Math.Clamp(coverage, 0, 1), 3),
                pace is { } measured ? Math.Round(measured, 1) : null, fastest, slowest,
                inTarget is { } share ? Math.Round(share, 3) : null));
            elapsedCursor = endElapsed;
        }

        return new WorkoutExecution(stages);
    }

    /// <summary>
    /// A watch's own countdown stops while it's paused; the clock here doesn't. So with pauses in the recording, a timed
    /// recovery only lines up with the plan when it wasn't run at the next work's pace, and when the runner isn't still
    /// jogging once a pause in it has ended and that work should have begun.
    /// </summary>
    private static bool LinesUp(Track track, List<(double From, double To)> pauses, double from, double to, SessionStep? next, double? justRun)
    {
        if (next is not { Kind: StepKind.Run, Pace: { } guide }) return true;
        var work = guide.Slowest.SecondsPerKilometre;
        // Whatever the guide says, as quick as the repeat just run is that repeat's pace, not a recovery's.
        if (PaceBetween(track, from, to, moving: true) <= Math.Max(work, (justRun ?? 0) * (1 + SessionAssessment.PaceToleranceFraction))) return false;
        var during = pauses.Where(p => p.From < to && p.To > from).ToList();
        if (during.Count == 0) return true;
        var start = Math.Max(to, during.Max(p => p.To));
        // The jog before the pause, when there was one, says what this runner's recovery looks like.
        var jog = PaceBetween(track, from, during[0].From, moving: false);
        var limit = jog > work ? Math.Min(work * StillRecoveringRatio, (work + jog.Value) / 2) : work * StillRecoveringRatio;
        return !(PaceBetween(track, start, start + AfterPauseSeconds, moving: false) > limit);
    }

    /// <summary>Seconds per km, or null when it's too short a time to say. Standing still is infinitely slow.</summary>
    private static double? PaceBetween(Track track, double from, double to, bool moving)
    {
        to = Math.Min(to, track.ElapsedSeconds);
        var (start, end) = (track.MetresAtElapsedSeconds(from), track.MetresAtElapsedSeconds(to));
        var seconds = moving ? track.MovingSecondsAt(end) - track.MovingSecondsAt(start) : to - from;
        return seconds < PaceWindowSeconds ? null : end > start ? seconds * 1000 / (end - start) : double.PositiveInfinity;
    }

    internal static bool IsPause(double metres, double seconds) =>
        metres <= MaximumPausedMetres && metres / seconds < Track.MinMovingMetresPerSecond;

    /// <summary>
    /// A planned time trial is its distance run as fast as it was run that day, wherever in the recording that is. The plan's
    /// windows count from the start, so a longer warm-up would time the wrong stretch: the trial's own part takes the
    /// quickest time over exactly its distance instead, on the clock, as its result is counted everywhere else.
    /// </summary>
    internal static (WorkoutExecution Execution, int Trial)? WithTrial(Activity run)
    {
        if (run is not { PlannedSession: { IsTimeTrial: true } planned, WorkoutExecution: { } execution }) return null;
        var parts = execution.Stages.Where(s => s.Kind == StepKind.Run).ToList();
        // A part by time or by effort could be the trial, and has no distance or pace to find it by. Leave the plan's windows then.
        if (parts.Any(s => s.PlannedSeconds >= SessionAssessment.MinimumContinuousSeconds || s is { PlannedMetres: >= RecordedTrial.ShortestMetres, FastestSecondsPerKm: null })
            || planned.EasyFastestPaceSecondsPerKm is not { } easy) return null;
        // The longest part that isn't easy running, as the coach picks it. An easy warm-up is never the trial.
        var hard = parts.Where(s => s.PlannedMetres >= RecordedTrial.ShortestMetres && s.FastestSecondsPerKm < easy - SessionAssessment.FrozenGuideRoundingSeconds).ToList();
        if (hard.Where(s => s.PlannedMetres == hard.Max(h => h.PlannedMetres)).ToList() is not [{ PlannedMetres: { } metres } trial]
            || RecordedTrial.Seconds(run, metres / 1000, easy) is not { } seconds) return null;
        var timed = trial with
        {
            RecordedMetres = metres,
            MovingSeconds = Math.Round(seconds, 1),
            ElapsedSeconds = Math.Round(seconds, 1),
            Coverage = 1,
            PaceSecondsPerKm = Math.Round(seconds * 1000 / metres, 1),
            InTargetShare = null,
        };
        return (new([.. execution.Stages.Select(s => s.Number == trial.Number ? timed : s)]), trial.Number);
    }

    private static bool Expand(IReadOnlyList<SessionStep> source, List<SessionStep> result, int depth)
    {
        if (depth > 4) return false;
        foreach (var step in source)
        {
            if (step.Kind == StepKind.Repeat)
            {
                if (step.Times is < 1 or > 50 || step.Block is null) return false;
                for (var i = 0; i < step.Times; i++) if (!Expand(step.Block, result, depth + 1)) return false;
            }
            else
            {
                if (step.DistanceKm is { } km ? !double.IsFinite(km) || km <= 0 : step.Duration is not { TotalSeconds: > 0 }) return false;
                result.Add(step);
            }

            if (result.Count > MaximumStages) return false;
        }

        return true;
    }
}

public sealed record StageExecution(int Number, StepKind Kind, double? PlannedMetres, double? PlannedSeconds,
    double RecordedMetres, double MovingSeconds, double ElapsedSeconds, double Coverage,
    double? PaceSecondsPerKm, double? FastestSecondsPerKm, double? SlowestSecondsPerKm, double? InTargetShare);
