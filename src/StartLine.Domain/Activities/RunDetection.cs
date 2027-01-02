using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Activities;

public enum DetectedRunType
{
    /// <summary>Too little to go on. The app says so rather than guessing.</summary>
    Unclear,
    Easy,
    LongRun,

    /// <summary>Quicker than this runner's usual running, but not hard for them.</summary>
    Steady,

    /// <summary>Long hard work, in one piece or a few. Tempo and threshold look the same in a recording.</summary>
    Tempo,
    Intervals,

    /// <summary>One hard effort for nearly the whole run, close to the best they've shown lately. Marked or not.</summary>
    TimeTrial,
}

/// <summary>A continuous stretch good enough to say something about a race. It shows what they can do at least, not at most.</summary>
public sealed record SustainedEffort(double DistanceMetres, TimeSpan Elapsed);

/// <summary>
/// What a run turned out to be, read from the recording and this runner's other recent runs. <see cref="WorkParts"/>,
/// <see cref="WorkMetres"/> and <see cref="WorkPaceSecondsPerKm"/> describe its faster part, if it had one.
/// </summary>
public sealed record DetectedRun(DetectedRunType Type, int WorkParts = 0, double WorkMetres = 0, double? WorkPaceSecondsPerKm = null, SustainedEffort? Effort = null)
{
    public static readonly DetectedRun Unclear = new(DetectedRunType.Unclear);

    /// <summary>
    /// Whether the plan's name for the session stands. Hills, fartlek, strides and race day can't be told from pace, so
    /// the recording never argues with them; nor does a run it can't read.
    /// </summary>
    public bool Fits(SessionType planned) => Type == DetectedRunType.Unclear || planned switch
    {
        SessionType.Hills or SessionType.Fartlek or SessionType.EasyWithStrides or SessionType.Race or SessionType.Strength => true,
        SessionType.Easy or SessionType.Recovery or SessionType.Shakeout => Type is DetectedRunType.Easy or DetectedRunType.LongRun,
        SessionType.LongRun or SessionType.MediumLongRun => Type is DetectedRunType.Easy or DetectedRunType.LongRun or DetectedRunType.Steady,
        SessionType.LongRunFastFinish or SessionType.LongRunRacePace => Type is DetectedRunType.LongRun or DetectedRunType.Steady or DetectedRunType.Tempo,
        SessionType.Tempo or SessionType.ProgressionRun or SessionType.RacePace => Type is DetectedRunType.Tempo or DetectedRunType.Steady or DetectedRunType.TimeTrial,
        // Short threshold repeats and intervals are the same shape: only the runner's own fitness tells them apart.
        SessionType.CruiseIntervals => Type is DetectedRunType.Tempo or DetectedRunType.Steady or DetectedRunType.Intervals,
        SessionType.Intervals => Type is DetectedRunType.Intervals or DetectedRunType.Tempo,
        _ => true,
    };
}

/// <summary>
/// Works out what a run was from how it was run, never from what it was called. Fast and slow mean fast and slow for this
/// runner: against their own usual pace and the best they've shown in the weeks around it. Worked out on each read and
/// never stored, so nothing outlives the runs it came from. Every threshold is a named constant with a test.
/// </summary>
public static class RunDetection
{
    /// <summary>Runs this many days either side say what's usual for the runner.</summary>
    public const int WindowDays = 42;

    /// <summary>Fewer other runs than this and there's no "usual" yet.</summary>
    public const int FewestOtherRuns = 3;

    /// <summary>This much quicker than usual is more than easy running.</summary>
    public const double FasterRatio = 1.08;

    /// <summary>This much quicker than usual is hard work.</summary>
    public const double HardRatio = 1.15;

    /// <summary>Repetitions shorter than this are intervals; longer ones are tempo work.</summary>
    public const int LongestIntervalSeconds = 360;
    public const int FewestIntervals = 3;

    /// <summary>One piece of work shorter than this doesn't change what the run was.</summary>
    public const int ShortestTempoSeconds = 480;

    public const double LongRunShare = 1.4;
    public const int ShortestLongRunMinutes = 60;

    /// <summary>In a long run, faster running under this share of the distance leaves it a long run.</summary>
    public const double LongRunWorkShare = 0.6;

    /// <summary>A time trial is nearly the whole recording.</summary>
    public const double TimeTrialShare = 0.8;

    /// <summary>An effort counts towards a race estimate from this far and this long.</summary>
    public const double ShortestEffortMetres = 3000;
    public const int ShortestEffortSeconds = 720;

    /// <summary>Within this share of the best they've shown lately. A gentler effort says little about how fast they could race.</summary>
    public const double NearBestShare = 0.03;

    /// <summary>After an effort this long, slowing down is a fade, not a cool-down, so it counts.</summary>
    public const double FadeCountsFromMetres = 15_000;

    /// <summary>A standard distance this close to the stretch found uses the exact time already measured for it.</summary>
    public const double SameDistanceShare = 0.02;

    /// <summary>Another fast stretch at least this share as long means repetitions: each had a rest before it, so none is a race.</summary>
    public const double RepetitionShare = 0.25;

    private const double ComparisonKm = 10;

    public static DetectedRun Of(Activity run, IEnumerable<Activity> runnersRuns) => Of(run, runnersRuns, []);

    public static DetectedRun Of(Activity run, IEnumerable<Activity> runnersRuns, IReadOnlyList<(double Km, double Pace)> reported, int? consentedMaxHeartRate = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(runnersRuns);
        var others = runnersRuns.Where(o => o.Id != run.Id && o.Kind != ActivityKind.Other
            && Math.Abs(o.LocalDate.DayNumber - run.LocalDate.DayNumber) <= WindowDays && o.PaceSecondsPerKm is > 0 and < double.PositiveInfinity).ToList();
        var samples = others.Select(o => (Km: o.DistanceKm, Pace: o.PaceSecondsPerKm)).ToList();
        if (samples.Count < FewestOtherRuns) samples.AddRange(reported);
        double? usual = samples.Count >= FewestOtherRuns ? UsualPace(samples) : null;
        var longRun = usual is not null && run.MovingTime.TotalMinutes >= ShortestLongRunMinutes
            && run.DistanceKm >= Median(samples.Select(o => o.Km)) * LongRunShare;

        if (run.PaceBlocks is not { Count: > 0 } recorded)
            return FromSplits(run, usual, longRun, consentedMaxHeartRate);

        var detected = Read(run, recorded, others, usual, longRun, consentedMaxHeartRate, evidence: true);
        if (detected.Type != DetectedRunType.Intervals) return detected;
        // A few short walks in a hard effort look like intervals. Without them it's read again, for what it was only: a jog
        // between repeats can look the same as a walk, so nothing joined this way is race evidence.
        var joined = PaceBlocks.JoinBriefBreaks(run);
        return joined.Count == recorded.Count ? detected : Read(run, joined, others, usual, longRun, consentedMaxHeartRate, evidence: false);
    }

    private static DetectedRun Read(Activity run, IReadOnlyList<PaceBlock> blocks, List<Activity> others, double? usual, bool longRun, int? consentedMaxHeartRate, bool evidence)
    {
        var work = Work(run, blocks, usual);
        if (work.Count >= FewestIntervals && Median(work.Select(b => b.Seconds)) < LongestIntervalSeconds)
            return Describe(DetectedRunType.Intervals, work);

        // Without other runs to compare with, only a clear pattern of repetitions can be told apart.
        if (usual is not { } pace) return DetectedRun.Unclear;
        var effort = evidence ? Effort(run, blocks, others, pace) : null;
        if (effort is not null && effort.DistanceMetres >= run.DistanceMetres * TimeTrialShare)
            return new(DetectedRunType.TimeTrial, 1, effort.DistanceMetres, effort.Elapsed.TotalSeconds * 1000 / effort.DistanceMetres, effort);

        // A sustained climb can be demanding even at easy pace. Never turn pulse into a faster race time.
        if (effort is null && blocks.Count == 1 && blocks[0].Seconds >= ShortestTempoSeconds
            && blocks[0].NetClimbMetres >= blocks[0].Metres * SustainedGrade && ElevatedEffort(run, consentedMaxHeartRate))
            return Describe(DetectedRunType.Tempo, [blocks[0]]);

        var sustained = work.Where(b => b.Seconds >= (work.Count > 1 ? LongestIntervalSeconds : ShortestTempoSeconds)).ToList();
        if (sustained.Count == 0) return new(longRun ? DetectedRunType.LongRun : work.Count > 1 ? DetectedRunType.Unclear : DetectedRunType.Easy);
        if (longRun && sustained.Sum(b => b.Metres) < run.DistanceMetres * LongRunWorkShare) return Describe(DetectedRunType.LongRun, sustained) with { Effort = effort };
        var hard = pace / WorkPace(sustained) >= HardRatio;
        // Quicker than usual the whole way, but over a long distance and not hard: still their long run.
        if (longRun && !hard) return new(DetectedRunType.LongRun);
        return Describe(hard ? DetectedRunType.Tempo : DetectedRunType.Steady, sustained) with { Effort = effort };
    }

    private const double SustainedGrade = 0.02;
    private const double HighEffortShare = 0.85;

    private static bool ElevatedEffort(Activity run, int? maximum) =>
        run.Source == ActivitySource.Upload && maximum is > 0 && run.AverageHeartRate is { } average
        && average <= maximum.Value && average >= maximum.Value * HighEffortShare;

    // Legacy kilometre splits contain moving times. They support broad labels only, never an elapsed race result.
    private static DetectedRun FromSplits(Activity run, double? usual, bool longRun, int? maximum)
    {
        if (usual is not { } pace || run.ElapsedTime.TotalSeconds > run.MovingTime.TotalSeconds * 1.05)
            return DetectedRun.Unclear;
        var full = run.Splits.Where(s => s.IsFullKilometre).ToList();
        if (full.Count < 3 || full.Count * 1000 < run.DistanceMetres * 0.8
            || full.Any(s => !IsBelievable(s.PaceSecondsPerKm))
            || full.Max(s => s.PaceSecondsPerKm) > full.Min(s => s.PaceSecondsPerKm) * 1.12)
            return DetectedRun.Unclear;
        if (full.All(s => s.ElevationChangeMetres >= s.DistanceMetres * SustainedGrade) && ElevatedEffort(run, maximum))
            return new(DetectedRunType.Tempo);
        if (longRun) return new(DetectedRunType.LongRun);
        var ratio = pace / run.PaceSecondsPerKm;
        if (ratio < FasterRatio) return new(DetectedRunType.Easy);
        if (full.Any(s => s.ElevationChangeMetres < -s.DistanceMetres * PaceBlocks.DownhillShare))
            return DetectedRun.Unclear;
        return new(ratio >= HardRatio ? DetectedRunType.Tempo : DetectedRunType.Steady);
    }

    /// <summary>The stretches run clearly quicker than usual. Coming down a hill doesn't count.</summary>
    private static List<PaceBlock> Work(Activity run, IReadOnlyList<PaceBlock> blocks, double? usual) =>
        [.. (blocks.Count == 1 ? blocks : blocks.Where(b => b.Faster))
            .Where(b => !b.Downhill && (usual is { } pace ? pace / b.PaceSecondsPerKm >= FasterRatio : blocks.Count > 1))];

    private static DetectedRun Describe(DetectedRunType type, List<PaceBlock> work) =>
        new(type, work.Count, Math.Round(work.Sum(b => b.Metres)), Math.Round(WorkPace(work), 1));

    private static double WorkPace(List<PaceBlock> work) => work.Sum(b => b.Seconds) * 1000 / work.Sum(b => b.Metres);

    /// <summary>
    /// The run's best continuous stretch, when it's hard for this runner and near the best they've shown. Recoveries can't
    /// be inside one, because they end it. Null for easy running, however long.
    /// </summary>
    private static SustainedEffort? Effort(Activity run, IReadOnlyList<PaceBlock> blocks, List<Activity> others, double usual)
    {
        // A treadmill's distance is the watch's guess, and an impossible kilometre means the GPS jumped.
        if (run.Kind == ActivityKind.TreadmillRun || run.Splits.Any(s => s.DistanceMetres >= 500 && !IsBelievable(s.PaceSecondsPerKm))) return null;
        var best = others.Where(o => o.Kind != ActivityKind.TreadmillRun).SelectMany(o => o.BestEfforts)
            .Where(e => e.DistanceMetres >= ShortestEffortMetres && IsBelievable(e.PaceSecondsPerKm))
            .Select(e => Comparable(e.DistanceMetres, e.Elapsed.TotalSeconds)).DefaultIfEmpty(double.PositiveInfinity).Min();
        var fast = blocks.Count == 1 ? blocks : blocks.Where(b => b.Faster).ToList();
        return fast
            .Where(b => !b.Downhill && !fast.Any(other => other != b && other.Metres >= b.Metres * RepetitionShare))
            .Select(b => Measure(run, b))
            .Where(e => e.DistanceMetres >= ShortestEffortMetres && e.Elapsed.TotalSeconds >= ShortestEffortSeconds
                && IsBelievable(e.Elapsed.TotalSeconds * 1000 / e.DistanceMetres))
            .Select(e => (Effort: e, Seconds: Comparable(e.DistanceMetres, e.Elapsed.TotalSeconds)))
            .Where(e => usual * ComparisonKm / e.Seconds >= HardRatio && e.Seconds <= best * (1 + NearBestShare))
            .OrderBy(e => e.Seconds).Select(e => e.Effort).FirstOrDefault();
    }

    private static SustainedEffort Measure(Activity run, PaceBlock block)
    {
        if (block.Metres >= FadeCountsFromMetres)
        {
            var before = run.PaceBlocks!.Where(b => b.StartMetres < block.StartMetres).Sum(b => b.Seconds);
            return new(run.DistanceMetres - block.StartMetres, run.ElapsedTime - TimeSpan.FromSeconds(before));
        }

        // The edges of a stretch are only good to a few seconds; a standard distance was timed exactly.
        var exact = run.BestEfforts.FirstOrDefault(e => Math.Abs(e.DistanceMetres - block.Metres) <= block.Metres * SameDistanceShare
            && Math.Abs(e.PaceSecondsPerKm - block.PaceSecondsPerKm) <= block.PaceSecondsPerKm * SameDistanceShare);
        return exact is null ? new(block.Metres, TimeSpan.FromSeconds(block.Seconds)) : new(exact.DistanceMetres, exact.Elapsed);
    }

    private static bool IsBelievable(double pace) => pace is >= 120 and <= 1200;

    /// <summary>Any distance as the 10 km time it's worth, so efforts of different lengths can be compared.</summary>
    private static double Comparable(double metres, double seconds) =>
        RaceTimePredictor.Predict(Distance.FromKilometres(metres / 1000), TimeSpan.FromSeconds(seconds), Distance.FromKilometres(ComparisonKm)).TotalSeconds;

    /// <summary>The pace half of their kilometres are run at or slower, so one fast session doesn't move it.</summary>
    private static double UsualPace(List<(double Km, double Pace)> runs)
    {
        var half = runs.Sum(r => r.Km) / 2;
        var km = 0d;
        foreach (var run in runs.OrderByDescending(r => r.Pace))
        {
            km += run.Km;
            if (km >= half) return run.Pace;
        }

        return runs[^1].Pace;
    }

    private static double Median(IEnumerable<double> source)
    {
        var values = source.Order().ToArray();
        var middle = values.Length / 2;
        return values.Length % 2 == 0 ? (values[middle - 1] + values[middle]) / 2 : values[middle];
    }
}
