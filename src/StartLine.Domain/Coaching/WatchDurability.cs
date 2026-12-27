using System.Globalization;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Coaching;

/// <param name="Summary">One plain sentence on what decided the status.</param>
/// <param name="Decoupling">Heart-rate drift on the longest easy long run, never on a tempo, interval or race-pace session.</param>
public sealed record WatchDurabilityRead(EnduranceStatus Status, int LongRuns, double LongestKm, string Summary)
{
    public double? Decoupling { get; init; }
}

/// <summary>
/// <see cref="Durability"/> for a private plan, read from the runner's own watch: the same window, the same number of
/// long runs and the same distance for the race. A watch trace also shows the walk breaks a heart-rate drift misses, and
/// whether a planned fast finish or race-pace stretch was held.
/// </summary>
public static class WatchDurability
{
    /// <summary>On a day the plan doesn't cover, a run this long can be a long run.</summary>
    public const double UnplannedLongRunMinutes = 75;

    /// <summary>More of a run than this at tempo pace or quicker makes it a tempo, interval or 4x4 session, not a long run.</summary>
    public const double QualityShare = 0.10;

    /// <summary>Walking for more than this share of the moving time says something about the run.</summary>
    public const double WalkedShare = 0.10;

    /// <summary>Walking this much more in the second half than the first is wearing down. Less is an even run-walk.</summary>
    public const double WalkingGrows = 1.5;

    /// <summary>Walks up to this long are water stops and crossings.</summary>
    public const double ShortWalkSeconds = 60;

    /// <summary>Walking up anything this steep is a sensible choice, not a fade.</summary>
    public const double SteepClimb = 0.06;

    /// <summary>A planned faster stretch may start this far from where the plan puts it.</summary>
    public const double SegmentSlackMetres = 500;

    /// <summary>A step this much quicker than the run's first one is a planned pick-up, whatever its zone.</summary>
    public const double PickUpSecondsPerKm = 10;

    /// <summary>Moving this much slower than the slow end of the plan's easy pace is walking.</summary>
    public const double WalkingPaceFactor = 1.25;

    /// <summary>Slower than this is standing still, which is neither running nor walking.</summary>
    public const double StandingMetresPerSecond = 0.5;

    /// <summary>Walking is judged over stretches this long, so one slow sample doesn't count.</summary>
    public const int StretchSeconds = 30;

    /// <summary>A trace that covers less of the run than this can't be judged.</summary>
    public const double TraceShare = 0.8;

    private enum Held { Unknown, Yes, Short, No }

    private sealed record LongRun(PersonalRun Run, bool Easy, bool Finished, Held Result);

    public static WatchDurabilityRead Read(WeeklyEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        var runs = WeeklyAssessments.Deduplicate(evidence.Runs.Where(r => r.Date >= evidence.ForWeek.AddDays(-7 * Durability.WindowWeeks) && r.Date < evidence.ForWeek));
        var known = runs.GroupBy(r => (evidence.ForWeek.DayNumber - 1 - r.Date.DayNumber) / 7)
            .Select(week => LongRunOf(week, evidence)).OfType<LongRun>().OrderBy(r => r.Run.Date).ToList();
        var finished = known.Where(r => r.Finished).ToList();
        var longest = Math.Round(finished.Select(r => r.Run.Kilometres).DefaultIfEmpty(0).Max(), 1);
        var enough = Durability.LongEnoughFor(evidence.Race.DistanceKm);
        var recent = known.TakeLast(3).ToList();
        var apart = recent.Count(r => r.Result == Held.No);
        // The longest easy run says the most about a long race, so it counts on its own.
        var longestEasy = known.Where(r => r.Easy && r.Run.Date >= evidence.ForWeek.AddDays(-WeeklyAssessments.LongestWindowDays))
            .OrderByDescending(r => r.Run.Kilometres).ThenByDescending(r => r.Run.Date).FirstOrDefault();

        var drift = longestEasy is null ? null : WeeklyAssessments.Decoupling(longestEasy.Run);
        WatchDurabilityRead As(EnduranceStatus status, string summary) => new(status, finished.Count, longest, summary) { Decoupling = drift };

        if (apart >= Durability.FadingRuns)
            return As(EnduranceStatus.Fading, $"{apart} of your last {recent.Count} long runs slowed, drifted, missed their planned pace, ended in walking or felt harder than planned.");
        if (longestEasy is { Result: Held.No })
            return As(EnduranceStatus.Fading, "Your longest recent run slowed, drifted, ended in walking or felt harder than planned.");
        if (finished.Count >= Durability.RunsToJudge && longest >= enough
            && recent.TakeLast(Durability.RunsToJudge).All(r => r.Finished && r.Result == Held.Yes))
            return As(EnduranceStatus.Durable, "Your recent long runs held together.");
        return As(EnduranceStatus.Building, longest < enough
            ? string.Create(CultureInfo.InvariantCulture, $"Endurance for this race shows once you've run about {enough:0} km.")
            : "Another long run that holds together would confirm your endurance.");
    }

    /// <summary>The week's long run: the one planned as such, or, on days this plan doesn't cover, the longest that isn't a quality session.</summary>
    private static LongRun? LongRunOf(IEnumerable<PersonalRun> week, WeeklyEvidence evidence)
    {
        PrivateSession? PlannedOn(DateOnly date) => evidence.Plan.Sessions.FirstOrDefault(s => s.Date == date && s.Type != SessionType.Strength);
        var longestFirst = week.OrderByDescending(r => r.Kilometres).ToList();
        var run = longestFirst.FirstOrDefault(r => PlannedOn(r.Date) is { } s && WeeklyAssessments.IsLong(s.Type))
            ?? longestFirst.FirstOrDefault(r => PlannedOn(r.Date) is null && Minutes(r) >= UnplannedLongRunMinutes && !IsQuality(r, evidence.Plan));
        if (run is null) return null;

        var planned = PlannedOn(run.Date);
        var segments = planned is null ? [] : FasterSegments(planned.Steps);
        // A planned fast finish or race-pace block changes pace and heart rate on purpose: judge those by their own paces.
        var easy = planned is null || (planned.Type == SessionType.LongRun && segments.Count == 0);
        var effort = planned is null ? null : evidence.Feedback.LastOrDefault(f => f.Date == run.Date && f.SessionType == planned.Type)?.Effort;
        var result = planned is not null && effort >= planned.TargetRpe + PersonalCoach.EffortMargin ? Held.No
            : Worst(easy ? EasyRunning(run, effort) : FasterRunning(run, segments), Walking(run, evidence.Plan));
        return new(run, easy, planned is null || run.Kilometres >= planned.DistanceKm * Durability.FinishedShare, result);
    }

    /// <summary>A tempo, interval or 4x4 session, told by its pace when no plan says so.</summary>
    private static bool IsQuality(PersonalRun run, PrivatePrescription plan) =>
        plan.Paces.FirstOrDefault(p => p.Zone == PaceZone.Tempo) is { } tempo
        && PersonalCoach.SecondsAtOrFaster(run.Samples, tempo.SlowestSecondsPerKm) > QualityShare * Minutes(run) * 60;

    private static Held Worst(Held running, Held walking) =>
        running == Held.No || walking == Held.No ? Held.No : walking == Held.Short ? Held.Short : running;

    private static Held EasyRunning(PersonalRun run, int? effort)
    {
        var drift = WeeklyAssessments.Decoupling(run);
        var fade = LateFade(run);
        return drift > WeeklyAssessments.DecouplingFading || fade * 100 > Durability.FadedPercent ? Held.No
            : effort is null && drift is null && fade is null ? Held.Unknown : Held.Yes;
    }

    private static Held Walking(PersonalRun run, PrivatePrescription plan) =>
        Walked(run, plan) is not { } walked || walked.First + walked.Second <= WalkedShare ? Held.Yes
            : walked.Second > walked.First * WalkingGrows ? Held.No : Held.Short;

    /// <summary>
    /// The planned faster stretches of a long run, in order, by where they start and end: anything at tempo, interval or
    /// race pace, and each step up of a progression. Steps without a pace of their own can't be judged.
    /// </summary>
    public static IReadOnlyList<(double FromMetres, double ToMetres, double Slowest)> FasterSegments(IReadOnlyList<PrivateStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var found = new List<(double, double, double)>();
        double at = 0;
        double? first = null;
        void Walk(IReadOnlyList<PrivateStep> list)
        {
            foreach (var step in list)
            {
                if (step.Kind == StepKind.Repeat)
                {
                    for (var i = 0; i < step.Times; i++) Walk(step.Steps);
                    continue;
                }

                var from = at;
                at += step.Kilometres * 1000;
                if (step.FastestSecondsPerKm is not { } fast || step.SlowestSecondsPerKm is not { } slow) continue;
                var pace = (fast + slow) / 2;
                first ??= pace;
                if (step.Kind == StepKind.Run && step.DurationSeconds is null or >= PersonalCoach.MinimumWorkStepSeconds
                    && (step.Zone is PaceZone.Tempo or PaceZone.Interval or PaceZone.Race || pace <= first - PickUpSecondsPerKm))
                    found.Add((from, at, slow));
            }
        }

        Walk(steps);
        return found;
    }

    /// <summary>
    /// Whether the faster stretches were held. Each is measured where the plan put it, give or take
    /// <see cref="SegmentSlackMetres"/>, with walking counted and standing left out. The last one decides: missing its pace,
    /// or slowing through it, by more than <see cref="Durability.FadedPercent"/> is falling apart.
    /// </summary>
    private static Held FasterRunning(PersonalRun run, IReadOnlyList<(double FromMetres, double ToMetres, double Slowest)> segments)
    {
        if (segments.Count == 0 || Moving(run) is not { } moving) return Held.Unknown;
        // A run cut short before a stretch was over never showed it.
        if (run.Kilometres * 1000 < segments[^1].ToMetres - SegmentSlackMetres) return Held.Unknown;
        const double limit = 1 + (Durability.FadedPercent / 100d);
        var held = true;
        for (var i = 0; i < segments.Count; i++)
        {
            var (from, to, slowest) = segments[i];
            if (Fastest(moving, from, to) is not { } best) return Held.Unknown;
            var length = to - from;
            var early = PaceBetween(moving, best.From, best.From + (length * 2 / 3));
            var late = PaceBetween(moving, best.From + (length * 2 / 3), best.From + length);
            if (i == segments.Count - 1 && (best.Pace > slowest * limit || late > early * limit)) return Held.No;
            held &= best.Pace <= slowest + RepAnalysis.PaceSlack && !(late > early * limit);
        }

        return held ? Held.Yes : Held.Short;
    }

    private static (double From, double Pace)? Fastest(List<Move> moving, double from, double to)
    {
        (double From, double Pace)? best = null;
        for (var shift = -SegmentSlackMetres; shift <= SegmentSlackMetres; shift += 100)
            if (from + shift >= 0 && PaceBetween(moving, from + shift, to + shift) is { } pace && (best is null || pace < best.Value.Pace))
                best = (from + shift, pace);
        return best;
    }

    /// <summary>Seconds per kilometre between two distances of the run. Null when the trace doesn't cover nearly all of it.</summary>
    private static double? PaceBetween(List<Move> moving, double from, double to)
    {
        double metres = 0, seconds = 0;
        foreach (var m in moving)
        {
            if (m.At < from || m.At >= to) continue;
            metres += m.Metres;
            seconds += m.Seconds;
        }

        return metres >= (to - from) * 0.95 ? seconds / metres * 1000 : null;
    }

    /// <summary>
    /// How much slower the run got, walking included and standing left out: its second half against its first, or its last
    /// third against the rest, whichever is worse. Null without a trace of an hour or more that covers the run.
    /// </summary>
    public static double? LateFade(PersonalRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (Moving(run) is not { } moving) return null;
        var total = moving.Sum(m => m.Metres);
        double SecondsPerMetre(double from, double to)
        {
            double at = 0, metres = 0, seconds = 0;
            foreach (var m in moving)
            {
                if (at >= from * total && at < to * total)
                {
                    metres += m.Metres;
                    seconds += m.Seconds;
                }

                at += m.Metres;
            }

            return seconds / metres;
        }

        return Math.Max((SecondsPerMetre(0.5, 1) / SecondsPerMetre(0, 0.5)) - 1, (SecondsPerMetre(2 / 3d, 1) / SecondsPerMetre(0, 2 / 3d)) - 1);
    }

    /// <summary>
    /// The share of all moving time spent walking in each half, against the plan's own easy pace. Water stops and steep
    /// climbs are left out. Null when it can't be measured.
    /// </summary>
    public static (double First, double Second)? Walked(PersonalRun run, PrivatePrescription plan)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(plan);
        if (Moving(run) is not { } moving || plan.Paces.FirstOrDefault(p => p.Zone == PaceZone.Easy) is not { } easy) return null;
        var middle = moving.Sum(m => m.Seconds) / 2;
        double all = 0, first = 0, second = 0, metres = 0, seconds = 0, climb = 0, walk = 0;
        void EndWalk()
        {
            if (walk > ShortWalkSeconds)
            {
                if (all - (walk / 2) < middle) first += walk;
                else second += walk;
            }

            walk = 0;
        }

        foreach (var m in moving)
        {
            metres += m.Metres;
            seconds += m.Seconds;
            climb += m.Climb;
            if (seconds < StretchSeconds) continue;
            var walking = seconds / metres * 1000 > easy.SlowestSecondsPerKm * WalkingPaceFactor && climb / metres < SteepClimb;
            if (!walking) EndWalk();
            all += seconds;
            if (walking) walk += seconds;
            (metres, seconds, climb) = (0, 0, 0);
        }

        EndWalk();
        return all > 0 ? (first / all, second / all) : null;
    }

    private static double Minutes(PersonalRun run) => run.Samples.Count < 2 ? 0 : (run.Samples[^1].Elapsed - run.Samples[0].Elapsed).TotalMinutes;

    /// <param name="At">Metres into the run where this step starts.</param>
    private sealed record Move(double At, double Metres, double Seconds, double Climb);

    private static List<Move>? Moving(PersonalRun run)
    {
        if (Minutes(run) < WeeklyAssessments.MinimumDecouplingMinutes) return null;
        var moving = run.Samples.Zip(run.Samples.Skip(1), (a, b) => new Move(a.DistanceMetres, b.DistanceMetres - a.DistanceMetres,
                (b.Elapsed - a.Elapsed).TotalSeconds, b.AltitudeMetres - a.AltitudeMetres ?? 0))
            .Where(m => m.Seconds is > 0 and <= PersonalCoach.MaximumPaceSampleGapSeconds && double.IsFinite(m.Metres) && m.Metres / m.Seconds >= StandingMetresPerSecond)
            .ToList();
        return moving.Sum(m => m.Metres) >= run.Kilometres * 1000 * TraceShare ? moving : null;
    }
}
