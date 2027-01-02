namespace StartLine.Domain.Activities;

/// <summary>
/// One stretch of a run held at roughly one speed. <see cref="Faster"/> is against the rest of the same run only: it says
/// nothing about how hard it was. Time is wall-clock, so a stop inside the stretch counts against it.
/// </summary>
public sealed record PaceBlock(double StartMetres, double Metres, double Seconds, bool Faster, double? NetClimbMetres = null)
{
    public double PaceSecondsPerKm => Seconds / (Metres / 1000);

    /// <summary>More than half a percent downhill overall: gravity did some of the work.</summary>
    public bool Downhill => NetClimbMetres is { } climb && climb < -Metres * PaceBlocks.DownhillShare;
}

/// <summary>
/// Splits a recording where the speed clearly changes, so a warm-up, each repetition, its recovery and a cool-down come
/// out as separate stretches. A run held at one speed is one stretch. No plan and no label is read. Kept with the run,
/// because the recording itself isn't, and deleted with it.
/// </summary>
public static class PaceBlocks
{
    public const int WindowSeconds = 10;

    /// <summary>Speeds are smoothed over this many windows, which hides strides and GPS jumps but keeps a 40-second rep.</summary>
    public const int SmoothingWindows = 5;

    /// <summary>The fast part has to be this much quicker than the rest, or the run counts as one steady stretch.</summary>
    public const double MinimumContrast = 0.08;

    /// <summary>Slower than this share of the run's usual speed is all just "slow": a stop isn't slower than a walk.</summary>
    public const double SlowestShare = 0.7;

    /// <summary>A dip this short (a road crossing, a water stop) doesn't break a stretch in two.</summary>
    public const int ShortestDipSeconds = 20;

    /// <summary>A burst shorter than this is a stride or a dash for the lights, not a repetition.</summary>
    public const int ShortestBurstSeconds = 40;

    public const double DownhillShare = 0.005;

    /// <summary>More than this many stretches is noise, not a session.</summary>
    public const int MaximumBlocks = 80;

    /// <summary>A slower bit up to this long can be a walk break: part of the effort around it, with the clock still running.</summary>
    public const int LongestBreakSeconds = 40;

    /// <summary>It also has to be this small next to the running on either side. A real recovery is a bigger part of a session.</summary>
    public const double BreakShare = 0.1;

    /// <summary>Two stretches this close in length are the same repetition.</summary>
    public const double SameLengthShare = 0.15;

    internal static IReadOnlyList<PaceBlock> Find(Track track)
    {
        var windows = (int)(track.ElapsedSeconds / WindowSeconds);
        if (windows < SmoothingWindows * 3) return [Whole(track)];

        var raw = new double[windows];
        for (var i = 0; i < windows; i++)
            raw[i] = (track.MetresAtElapsedSeconds((i + 1) * WindowSeconds) - track.MetresAtElapsedSeconds(i * WindowSeconds)) / WindowSeconds;
        var moving = raw.Where(v => v >= Track.MinMovingMetresPerSecond).ToArray();
        if (moving.Length == 0) return [Whole(track)];
        var floor = Median(moving) * SlowestShare;
        var speed = new double[windows];
        for (var i = 0; i < windows; i++)
        {
            var from = Math.Max(0, i - SmoothingWindows / 2);
            speed[i] = Math.Max(floor, Median(raw[from..Math.Min(windows, i + SmoothingWindows / 2 + 1)]));
        }

        if (Threshold(speed) is not { } threshold) return [Whole(track)];
        var fast = speed.Select(v => v > threshold).ToArray();
        Absorb(fast, value: false, ShortestDipSeconds / WindowSeconds);
        Absorb(fast, value: true, ShortestBurstSeconds / WindowSeconds - 1);
        var blocks = new List<PaceBlock>();
        for (var start = 0; start < windows;)
        {
            var end = start;
            while (end < windows && fast[end] == fast[start]) end++;
            var to = end == windows ? track.ElapsedSeconds : end * WindowSeconds;
            if (Between(track, start * WindowSeconds, to, fast[start]) is { } block) blocks.Add(block);
            start = end;
        }

        return blocks.Count is 0 or > MaximumBlocks || blocks.All(b => b.Faster) || !blocks.Any(b => b.Faster) ? [Whole(track)] : blocks;
    }

    /// <summary>
    /// A run's stretches, with the faster ones joined where only a brief break came between them. Its time and distance stay
    /// in. When most of the stretches come in matching lengths they were run as repetitions, so nothing is joined, however
    /// short the rest was. This only says what kind of run it was: a jog between repeats can look the same as a walk, so a
    /// joined stretch is never race evidence. Done on reading, so runs already kept are read the same way.
    /// </summary>
    internal static IReadOnlyList<PaceBlock> JoinBriefBreaks(Activity run)
    {
        var blocks = run.PaceBlocks ?? [];
        if (AreRepetitions([.. blocks.Where(b => b.Faster)])) return blocks;
        // A complete standstill covers no distance, so it isn't kept as a stretch. Two faster ones in a row show where one was.
        var stops = blocks.Zip(blocks.Skip(1)).Count(pair => pair.First.Faster && pair.Second.Faster);
        var stop = stops == 0 ? 0 : Math.Max(0, run.ElapsedTime.TotalSeconds - blocks.Sum(b => b.Seconds)) / stops;
        var joined = new List<PaceBlock>();
        for (var i = 0; i < blocks.Count;)
        {
            var last = i;
            var stood = 0d;
            while (blocks[last].Faster && last + 1 < blocks.Count)
            {
                if (blocks[last + 1].Faster && IsBrief(stop, blocks[last], blocks[last + 1])) (last, stood) = (last + 1, stood + stop);
                else if (!blocks[last + 1].Faster && last + 2 < blocks.Count && blocks[last + 2].Faster
                    && IsBrief(blocks[last + 1].Seconds, blocks[last], blocks[last + 2])) last += 2;
                else break;
            }

            var effort = blocks.Skip(i).Take(last - i + 1).ToList();
            if (last == i) joined.AddRange(effort);
            else
            {
                joined.Add(new(effort[0].StartMetres, Math.Round(effort.Sum(b => b.Metres), 1), Math.Round(effort.Sum(b => b.Seconds) + stood, 1), true,
                    effort.All(b => b.NetClimbMetres is not null) ? Math.Round(effort.Sum(b => b.NetClimbMetres!.Value), 1) : null));
            }

            i = last + 1;
        }

        return joined;
    }

    private static bool IsBrief(double seconds, PaceBlock before, PaceBlock after) =>
        seconds <= LongestBreakSeconds && seconds <= (before.Seconds + after.Seconds) * BreakShare;

    /// <summary>Repeats, ladders and mixed sets: most stretches have another one of their own length.</summary>
    private static bool AreRepetitions(PaceBlock[] stretches) =>
        stretches.Count(b => stretches.Any(o => o != b && Math.Abs(o.Metres - b.Metres) <= b.Metres * SameLengthShare)) * 2 > stretches.Length;

    private static PaceBlock Whole(Track track) => Between(track, 0, track.ElapsedSeconds, faster: false)!;

    private static PaceBlock? Between(Track track, double from, double to, bool faster)
    {
        var start = track.MetresAtElapsedSeconds(from);
        var end = track.MetresAtElapsedSeconds(to);
        if (end - start < 1) return null;
        double? climb = track.AltitudeAt(start) is { } low && track.AltitudeAt(end) is { } high ? Math.Round(high - low, 1) : null;
        return new(Math.Round(start, 1), Math.Round(end - start, 1), Math.Round(to - from, 1), faster, climb);
    }

    /// <summary>The speed that best splits the run into a slow and a fast group (Otsu's method), or null when they're too alike.</summary>
    private static double? Threshold(double[] speed)
    {
        var sorted = speed.Order().ToArray();
        var total = sorted.Sum();
        var below = 0d;
        var best = (Score: 0d, At: 0);
        for (var i = 0; i < sorted.Length - 1; i++)
        {
            below += sorted[i];
            if (sorted[i + 1] <= sorted[i]) continue;
            var slow = below / (i + 1);
            var quick = (total - below) / (sorted.Length - i - 1);
            var score = (i + 1d) * (sorted.Length - i - 1) * (quick - slow) * (quick - slow);
            if (score > best.Score) best = (score, i + 1);
        }

        if (best.At == 0) return null;
        return sorted[best.At..].Average() < sorted[..best.At].Average() * (1 + MinimumContrast) ? null : (sorted[best.At - 1] + sorted[best.At]) / 2;
    }

    /// <summary>Turns stretches of <paramref name="value"/> no longer than <paramref name="longest"/> windows into what surrounds them.</summary>
    private static void Absorb(bool[] fast, bool value, int longest)
    {
        for (var start = 0; start < fast.Length;)
        {
            var end = start;
            while (end < fast.Length && fast[end] == fast[start]) end++;
            if (fast[start] == value && end - start <= longest && (value || start > 0 && end < fast.Length))
                Array.Fill(fast, !value, start, end - start);
            start = end;
        }
    }

    private static double Median(double[] values)
    {
        var sorted = values.Order().ToArray();
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 0 ? (sorted[middle - 1] + sorted[middle]) / 2 : sorted[middle];
    }
}
