using StartLine.Domain.Activities;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Coaching;

/// <summary>
/// How the reps of one interval or tempo session went, read from the watch trace: how many work reps were found, the
/// pace of each, how far apart they were (spread), whether they slowed (fade) and how long the recoveries were.
/// Warm-up, cool-down and stops are never a rep: a rep is a continuous stretch at or near the work pace.
/// </summary>
public sealed record RepRead(int Planned, int Found, IReadOnlyList<double> PaceSecondsPerKm, double? SpreadSeconds, double? FadeSeconds,
    double? RecoverySeconds, double? PlannedRecoverySeconds)
{
    public const double RepeatableSpread = 10;
    public const double RepeatableFade = 8;
    public const double FoundShare = 0.8;

    /// <summary>Found nearly all reps, kept them within 10 s/km of each other and didn't slow more than 8 s/km.</summary>
    public bool Repeatable => Found >= FoundShare * Planned && SpreadSeconds <= RepeatableSpread && FadeSeconds <= RepeatableFade;
}

public static class RepAnalysis
{
    /// <summary>A sample counts as work when its 10-second pace is within this many s/km of the slowest work pace.</summary>
    public const double PaceSlack = 8;

    /// <summary>Breaks shorter than this inside a rep (a GPS blip, a crossing) don't end it.</summary>
    public const double MaxGapSeconds = 10;

    /// <summary>A stretch shorter than this share of the shortest planned rep isn't a rep.</summary>
    public const double MinimumRepShare = 0.6;

    /// <summary>The planned work reps of a session in order, repeats expanded: duration (estimated from distance) and slowest pace.</summary>
    public static IReadOnlyList<(double Seconds, double Slowest)> PlannedReps(IReadOnlyList<PrivateStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var reps = new List<(double, double)>();
        foreach (var step in steps)
        {
            if (step.Kind == StepKind.Repeat)
            {
                var inner = PlannedReps(step.Steps);
                for (var i = 0; i < step.Times; i++) reps.AddRange(inner);
                continue;
            }

            if (step.Kind != StepKind.Run || step.Zone is not (PaceZone.Tempo or PaceZone.Interval or PaceZone.Race)
                || step.FastestSecondsPerKm is not { } fast || step.SlowestSecondsPerKm is not { } slow) continue;
            reps.Add((step.DurationSeconds ?? step.DistanceKm!.Value * (fast + slow) / 2, slow));
        }

        return reps;
    }

    /// <summary>The planned recovery between reps, averaged; null when the session has none.</summary>
    public static double? PlannedRecovery(IReadOnlyList<PrivateStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var recoveries = new List<double>();
        void Walk(IReadOnlyList<PrivateStep> list)
        {
            foreach (var step in list)
            {
                if (step.Kind == StepKind.Repeat) Walk(step.Steps);
                else if (step.Kind == StepKind.Recover)
                    recoveries.Add(step.DurationSeconds ?? (step.DistanceKm is { } km && step.SlowestSecondsPerKm is { } slow ? km * slow : double.NaN));
            }
        }

        Walk(steps);
        var known = recoveries.Where(double.IsFinite).ToList();
        return known.Count == 0 ? null : known.Average();
    }

    /// <summary>The reps found in <paramref name="samples"/>, or null when the session has fewer than two planned reps.</summary>
    public static RepRead? Read(IReadOnlyList<ActivitySample> samples, IReadOnlyList<PrivateStep> steps)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(steps);
        var planned = PlannedReps(steps);
        if (planned.Count < 2 || samples.Count < 3) return null;
        var slowest = planned.Max(r => r.Slowest);
        var minimum = MinimumRepShare * planned.Min(r => r.Seconds);

        // Mark each sample as work or not by its pace over the next ten seconds.
        var segments = new List<(int Start, int End)>();
        int? start = null;
        var lastFast = -1;
        var j = 0;
        for (var i = 0; i < samples.Count - 1; i++)
        {
            if (j < i) j = i;
            while (j < samples.Count - 1 && (samples[j].Elapsed - samples[i].Elapsed).TotalSeconds < 10
                && !PersonalCoach.IsPaused(samples[j], samples[j + 1])) j++;
            var seconds = (samples[j].Elapsed - samples[i].Elapsed).TotalSeconds;
            var metres = samples[j].DistanceMetres - samples[i].DistanceMetres;
            var fast = seconds > 0 && double.IsFinite(metres) && metres > 0 && 1000 * seconds / metres <= slowest + PaceSlack;
            if (fast)
            {
                if (start is null || (samples[i].Elapsed - samples[lastFast].Elapsed).TotalSeconds > MaxGapSeconds)
                {
                    if (start is { } s0) segments.Add((s0, lastFast));
                    start = i;
                }

                lastFast = i;
            }
        }

        if (start is { } s1) segments.Add((s1, lastFast));
        double Duration((int Start, int End) seg) => (samples[seg.End].Elapsed - samples[seg.Start].Elapsed).TotalSeconds;
        var reps = segments.Where(seg => Duration(seg) >= minimum)
            .OrderByDescending(Duration).Take(planned.Count).OrderBy(seg => seg.Start).ToList();
        var paces = reps.Select(seg =>
        {
            var metres = samples[seg.End].DistanceMetres - samples[seg.Start].DistanceMetres;
            return Math.Round(1000 * Duration(seg) / metres, 1);
        }).ToList();
        var gaps = reps.Zip(reps.Skip(1)).Select(p => (samples[p.Second.Start].Elapsed - samples[p.First.End].Elapsed).TotalSeconds).ToList();
        return new RepRead(planned.Count, reps.Count, paces,
            paces.Count >= 2 ? Math.Round(paces.Max() - paces.Min(), 1) : null,
            paces.Count >= 2 ? Math.Round(paces[^1] - paces[0], 1) : null,
            gaps.Count > 0 ? Math.Round(gaps.Average()) : null,
            PlannedRecovery(steps) is { } recovery ? Math.Round(recovery) : null);
    }
}
