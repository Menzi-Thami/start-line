using System.Globalization;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Coaching;

/// <param name="Summary">One plain sentence on what decided the status.</param>
public sealed record WatchDurabilityRead(EnduranceStatus Status, int LongRuns, double LongestKm, string Summary);

/// <summary>
/// <see cref="Durability"/> for a private plan, read from the runner's own watch: the same window, the same number of
/// long runs and the same distance for the race. A watch trace also shows the walk breaks a heart-rate drift misses.
/// </summary>
public static class WatchDurability
{
    /// <summary>An easy long run with more than this share of its moving time walked didn't hold together.</summary>
    public const double WalkedShare = 0.10;

    /// <summary>Moving this much slower than the slow end of the plan's easy pace is walking.</summary>
    public const double WalkingPaceFactor = 1.25;

    /// <summary>Slower than this is standing still, which is neither running nor walking.</summary>
    public const double StandingMetresPerSecond = 0.5;

    /// <summary>Walking is judged over stretches this long, so one slow sample doesn't count.</summary>
    public const int StretchSeconds = 30;

    /// <summary>A trace that covers less of the run than this can't be judged.</summary>
    public const double TraceShare = 0.8;

    private sealed record LongRun(PersonalRun Run, bool Easy, bool Finished, bool FellApart, bool Judged);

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
        var apart = recent.Count(r => r.FellApart);
        // The longest easy run says the most about a long race, so it counts on its own.
        var longestEasy = known.Where(r => r.Easy && r.Run.Date >= evidence.ForWeek.AddDays(-WeeklyAssessments.LongestWindowDays))
            .OrderByDescending(r => r.Run.Kilometres).ThenByDescending(r => r.Run.Date).FirstOrDefault();

        if (apart >= Durability.FadingRuns)
            return new(EnduranceStatus.Fading, finished.Count, longest,
                $"{apart} of your last {recent.Count} long runs slowed, drifted, needed walk breaks or felt harder than planned.");
        if (longestEasy is { FellApart: true })
            return new(EnduranceStatus.Fading, finished.Count, longest, "Your longest recent run slowed, drifted, needed walk breaks or felt harder than planned.");
        if (finished.Count >= Durability.RunsToJudge && longest >= enough
            && recent.TakeLast(Durability.RunsToJudge).All(r => r.Finished && !r.FellApart && r.Judged))
            return new(EnduranceStatus.Durable, finished.Count, longest, "Your recent long runs held together.");
        return new(EnduranceStatus.Building, finished.Count, longest, longest < enough
            ? string.Create(CultureInfo.InvariantCulture, $"Endurance for this race shows once you've run about {enough:0} km.")
            : "Another long run that holds together would confirm your endurance.");
    }

    /// <summary>The week's long run: the one planned as such, or, on days this plan doesn't cover, the longest of an hour or more.</summary>
    private static LongRun? LongRunOf(IEnumerable<PersonalRun> week, WeeklyEvidence evidence)
    {
        PrivateSession? PlannedOn(DateOnly date) => evidence.Plan.Sessions.FirstOrDefault(s => s.Date == date && s.Type != SessionType.Strength);
        var longestFirst = week.OrderByDescending(r => r.Kilometres).ToList();
        var run = longestFirst.FirstOrDefault(r => PlannedOn(r.Date) is { } s && WeeklyAssessments.IsLong(s.Type))
            ?? longestFirst.FirstOrDefault(r => PlannedOn(r.Date) is null && Minutes(r) >= WeeklyAssessments.MinimumDecouplingMinutes);
        if (run is null) return null;

        var planned = PlannedOn(run.Date);
        // A planned fast finish or race-pace block changes pace and heart rate on purpose.
        var easy = planned is null or { Type: SessionType.LongRun };
        var effort = planned is null ? null : evidence.Feedback.LastOrDefault(f => f.Date == run.Date && f.SessionType == planned.Type)?.Effort;
        var drift = WeeklyAssessments.Decoupling(run);
        var fade = LateFade(run);
        var fellApart = (planned is not null && effort >= planned.TargetRpe + PersonalCoach.EffortMargin)
            || (easy && (drift > WeeklyAssessments.DecouplingFading || fade * 100 > Durability.FadedPercent || Walked(run, evidence.Plan) > WalkedShare));
        return new(run, easy, planned is null || run.Kilometres >= planned.DistanceKm * Durability.FinishedShare, fellApart,
            effort is not null || drift is not null || fade is not null);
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

    /// <summary>The share of moving time spent walking, against the plan's own easy pace. Null when it can't be measured.</summary>
    public static double? Walked(PersonalRun run, PrivatePrescription plan)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(plan);
        if (Moving(run) is not { } moving || plan.Paces.FirstOrDefault(p => p.Zone == PaceZone.Easy) is not { } easy) return null;
        double walked = 0, all = 0, metres = 0, seconds = 0;
        foreach (var m in moving)
        {
            metres += m.Metres;
            seconds += m.Seconds;
            if (seconds < StretchSeconds) continue;
            if (seconds / metres * 1000 > easy.SlowestSecondsPerKm * WalkingPaceFactor) walked += seconds;
            all += seconds;
            (metres, seconds) = (0, 0);
        }

        return all > 0 ? walked / all : null;
    }

    private static double Minutes(PersonalRun run) => run.Samples.Count < 2 ? 0 : (run.Samples[^1].Elapsed - run.Samples[0].Elapsed).TotalMinutes;

    private static List<(double Metres, double Seconds)>? Moving(PersonalRun run)
    {
        if (Minutes(run) < WeeklyAssessments.MinimumDecouplingMinutes) return null;
        var moving = run.Samples.Zip(run.Samples.Skip(1), (a, b) => (Metres: b.DistanceMetres - a.DistanceMetres, Seconds: (b.Elapsed - a.Elapsed).TotalSeconds))
            .Where(m => m.Seconds is > 0 and <= PersonalCoach.MaximumPaceSampleGapSeconds && double.IsFinite(m.Metres) && m.Metres / m.Seconds >= StandingMetresPerSecond)
            .ToList();
        return moving.Sum(m => m.Metres) >= run.Kilometres * 1000 * TraceShare ? moving : null;
    }
}
