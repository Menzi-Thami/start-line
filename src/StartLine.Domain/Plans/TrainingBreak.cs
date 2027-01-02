using StartLine.Domain.Coaching;
using StartLine.Domain.Common;

namespace StartLine.Domain.Plans;

public enum BreakReason { Holiday, Work, Travel, Personal, Illness, Injury }

/// <summary>What the runner wants to do while they're away.</summary>
public enum BreakActivity
{
    /// <summary>No training at all.</summary>
    Rest,

    /// <summary>A few short easy runs a week.</summary>
    LightRunning,

    /// <summary>Less distance, with one hard session a week kept as written.</summary>
    MaintainFitness,

    /// <summary>Easy runs on the days the runner says they have.</summary>
    Flexible,
}

/// <summary>How the plan takes a runner back, by how long they were away.</summary>
public enum BreakReturn { Resume, EaseBack, ReducedWeek, RebuildEndurance, Reassess }

/// <summary>A race date moved to make room for a break.</summary>
public sealed record RaceMove(DateOnly From, DateOnly To);

/// <summary>
/// Time off the runner planned: from <paramref name="From"/> up to, not including, <paramref name="Back"/>, the day training
/// starts again. Being away is a choice, never a missed session.
/// </summary>
/// <param name="Days">The weekdays they can run, for <see cref="BreakActivity.Flexible"/>.</param>
/// <param name="FitnessShare">How much of the planned distance they were really running before it, so the way back starts from there.</param>
/// <param name="KnownFromTheStart">Entered while the plan was first built, so its recovery weeks are placed around it.</param>
/// <param name="WelcomedBack">When they said they're ready to train again.</param>
/// <param name="EnteredOn">When a break that had already begun was entered. Its days before then were written as training.</param>
/// <param name="Ran">The days they did train before they entered it, which stay exactly as they were.</param>
/// <param name="RaceMoved">Their own race date moved for this break, so taking the break back moves the race back too.</param>
public sealed record TrainingBreak(Guid Id, DateOnly From, DateOnly Back, BreakReason Reason, BreakActivity Activity,
    IReadOnlyList<DayOfWeek>? Days = null, double FitnessShare = 1, bool KnownFromTheStart = false, DateOnly? WelcomedBack = null,
    RaceMove? RaceMoved = null, DateOnly? EnteredOn = null, IReadOnlyList<DateOnly>? Ran = null)
{
    public int Length => Back.DayNumber - From.DayNumber;

    /// <summary>Illness and injury come back by their own, slower rules, and never with training during the break.</summary>
    public bool IsRecovery => Reason is BreakReason.Illness or BreakReason.Injury;

    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<DateOnly> Dates => Enumerable.Range(0, Math.Max(0, Length)).Select(From.AddDays);

    public bool Covers(DateOnly day) => day >= From && day < Back;

    /// <summary>A day of the break with training still to take out: not one the runner trained on before they entered it.</summary>
    public bool Clears(DateOnly day) => Covers(day) && Ran?.Contains(day) != true;

    /// <summary>A day of the break that had already gone by when it was entered.</summary>
    public bool WasOver(DateOnly day) => Covers(day) && day < EnteredOn;
}

/// <summary>
/// The way back from a break. The first week starts at <paramref name="StartShare"/> of what the runner was doing before it and
/// earns <paramref name="WeeklyStep"/> more of it each week, until the plan asks for no more than that.
/// </summary>
/// <param name="EasyDays">Days of easy running before hard sessions return.</param>
/// <param name="ShortRuns">First runs back held to <see cref="LifeHappens.ComebackCapKm"/>.</param>
public sealed record WayBack(BreakReturn Kind, double StartShare, double WeeklyStep, int EasyDays, int ShortRuns = 0);

/// <summary>
/// Lays a runner's breaks over their plan: the sessions while they're away, and a gentle way back. It only ever takes
/// training away, so nothing missed is made up, and it never touches the race. The plan underneath, private or not, stays
/// as written, which is what lets a break be shortened, extended or cancelled.
/// </summary>
public static class TrainingBreaks
{
    public const int MaxLengthDays = 182;
    public const int MaxPerPlan = 20;

    /// <summary>Breaks this close together count as one, so "I need more time" isn't treated as a short break.</summary>
    public const int SameBreakWithinDays = 7;

    public const double LightRunKm = 5;
    public const int LightRunsPerWeek = 3;
    public const double MaintainShare = 0.6;
    public const double FlexibleRunKm = 8;
    public const double ShortestRunKm = 3;

    // The most a week back may grow once the runner is past what they did before.
    private const double GrowthPastBefore = 0.1;

    /// <summary>How quickly someone comes back from this many days away.</summary>
    public static WayBack For(int days, BreakReason reason, BreakActivity activity)
    {
        var sick = reason is BreakReason.Illness or BreakReason.Injury;
        // Running while away holds on to fitness, so those days cost less. Days spent ill or injured always count in full.
        var cost = sick ? days : (int)Math.Ceiling(days * activity switch
        {
            BreakActivity.LightRunning or BreakActivity.Flexible => 0.5,
            BreakActivity.MaintainFitness => 0.25,
            _ => 1.0,
        });
        WayBack way = cost switch
        {
            <= 3 => new(BreakReturn.Resume, 1, 0, EasyDays: 1),
            <= 7 => new(BreakReturn.EaseBack, 0.8, 0.2, EasyDays: 4),
            <= 14 => new(BreakReturn.ReducedWeek, 0.65, 0.15, EasyDays: 7),
            <= 28 => new(BreakReturn.RebuildEndurance, 0.5, 0.1, EasyDays: 14),
            _ => new(BreakReturn.Reassess, 0.4, 0.1, EasyDays: 21),
        };
        return reason switch
        {
            BreakReason.Illness => way with { StartShare = Math.Max(0.4, way.StartShare - 0.15), WeeklyStep = Math.Max(0.15, way.WeeklyStep), EasyDays = Math.Max(7, way.EasyDays), ShortRuns = 2 },
            BreakReason.Injury => way with { StartShare = Math.Max(0.35, way.StartShare - 0.25), WeeklyStep = 0.1, EasyDays = Math.Max(14, way.EasyDays), ShortRuns = 3 },
            _ => way,
        };
    }

    /// <summary>The way back from the last of <paramref name="breaks"/> up to and including <paramref name="last"/>, counting the ones it follows on from.</summary>
    public static WayBack For(TrainingBreak last, IReadOnlyList<TrainingBreak> breaks)
    {
        ArgumentNullException.ThrowIfNull(last);
        var run = RunUpTo(last, breaks);
        var reason = run.Select(b => b.Reason).Where(r => r is BreakReason.Illness or BreakReason.Injury).DefaultIfEmpty(last.Reason).Max();
        return For(run.Sum(b => b.Length), reason, run.MinBy(b => b.Activity)!.Activity);
    }

    /// <summary>The break and the ones just before it with no real training in between, oldest first.</summary>
    public static IReadOnlyList<TrainingBreak> RunUpTo(TrainingBreak last, IReadOnlyList<TrainingBreak> breaks)
    {
        ArgumentNullException.ThrowIfNull(last);
        ArgumentNullException.ThrowIfNull(breaks);
        List<TrainingBreak> run = [last];
        foreach (var earlier in breaks.Where(b => b.Back <= last.From).OrderByDescending(b => b.From))
        {
            if (run[0].From.DayNumber - earlier.Back.DayNumber > SameBreakWithinDays) break;
            run.Insert(0, earlier);
        }

        return run;
    }

    /// <summary>The plan as the runner will follow it. <paramref name="plan"/> is the plan as written.</summary>
    /// <param name="rebuiltFrom">From here the plan was already rebuilt for the runner's own level, so it isn't scaled back again.</param>
    /// <param name="growsFromReal">Version 5: once back to what they did before, every week and long run grows from the biggest one really run since.</param>
    /// <param name="generated">The plan its taper was written in, when <paramref name="plan"/> also holds days kept from before a change of level.</param>
    public static TrainingPlan Apply(TrainingPlan plan, IReadOnlyList<TrainingBreak>? breaks, DateOnly? rebuiltFrom = null, bool growsFromReal = false, TrainingPlan? generated = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (breaks is not { Count: > 0 }) return plan;
        var ordered = breaks.OrderBy(b => b.From).ToList();
        var returns = new Return?[ordered.Count];
        var since = (Km: 0.0, WrittenKm: 0.0);
        // The biggest week the taper was written to come down from. A week from before a rebuild, even in part, isn't one.
        var peakKm = (generated ?? plan).Weeks.Where(w => w.Phase is not (TrainingPhase.Taper or TrainingPhase.RaceWeek) && !(w.StartDate < rebuiltFrom))
            .Select(w => w.PlannedKm).DefaultIfEmpty().Max();
        for (var i = 0; i < ordered.Count; i++)
        {
            var rest = ordered[i];
            var asPlanned = plan;
            plan = Away(plan, rest);
            // The next break's own way back takes over from here.
            var until = i + 1 < ordered.Count ? ordered[i + 1].From : plan.RaceDate;
            if (rebuiltFrom > rest.Back && rebuiltFrom < until) until = rebuiltFrom.Value;
            var (first, scale) = (RunUpTo(rest, ordered)[0], rebuiltFrom != rest.Back);
            if (!growsFromReal)
            {
                plan = Before(plan, first.From) is { } before ? ComeBack(plan, rest, For(rest, ordered), before, until, scale) : plan;
                continue;
            }

            var earlier = ordered.IndexOf(first) - 1;
            var from = returns[i] = ReturnTo(asPlanned, rest, first, For(rest, ordered), earlier < 0 ? null : ordered[earlier], earlier < 0 ? null : returns[earlier]);
            if (from is null) continue;
            var back = ComeBack(plan, rest, from.Way, from.Before, until, scale, growsFromReal: true);
            if (scale) (plan, since) = GrowFromReal(plan, back, rest, from, until, since, peakKm);
            else (plan, since) = (back, default);
            // A rebuild starts the plan itself from less, so there's no way back left to finish.
            if (!scale) returns[i] = null;
        }

        return plan with { Breaks = ordered };
    }

    /// <summary>
    /// Takes the training nobody did out of days that had gone by when a break was entered, so it never shows as missed. Last of
    /// all, over the past as it was remembered: the sessions themselves are kept there, and come back if the break is cancelled.
    /// </summary>
    public static TrainingPlan Forget(TrainingPlan plan, IReadOnlyList<TrainingBreak>? breaks)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (breaks?.Any(b => b.EnteredOn is not null) != true) return plan;
        bool Gone(PlannedSession s) => breaks.Any(b => b.WasOver(s.Date) && b.Clears(s.Date)) && s.Type != SessionType.Race && !s.IsEvent;
        return plan with { Weeks = [.. plan.Weeks.Select(w => w.Sessions.Any(Gone) ? w with { Sessions = [.. w.Sessions.Where(s => !Gone(s))] } : w)] };
    }

    /// <summary>
    /// The coach's calls, without the ones that read time away as falling short. The runner may only say they were away after
    /// the coach has judged the week. A call that heard about pain stands.
    /// </summary>
    public static IReadOnlyList<CoachDecision> Forgive(IReadOnlyList<CoachDecision> calls, IReadOnlyList<TrainingBreak>? breaks)
    {
        ArgumentNullException.ThrowIfNull(calls);
        if (breaks is not { Count: > 0 } || !calls.Any(FellShort)) return calls;
        return [.. calls.Select(c => FellShort(c) && breaks.Any(b => b.From < c.WeekStart && b.Back > c.WeekStart.AddDays(-7))
            ? CoachDecision.AsPlanned(c.WeekStart, CoachVerdict.OnTrack, CoachReason.BackFromABreak) with { Fitness = c.Fitness, PaceFactor = c.PaceFactor, Goal = c.Goal } : c)];
    }

    private static bool FellShort(CoachDecision call) => call.Verdict == CoachVerdict.Struggling && call.Reasons.Contains(CoachReason.MissedVolume);

    /// <summary>Whether a break, or the way back from one, changes what the plan asks for on these days.</summary>
    public static bool Changes(TrainingPlan written, IReadOnlyList<TrainingBreak>? breaks, DateOnly from, DateOnly to)
    {
        ArgumentNullException.ThrowIfNull(written);
        if (breaks is not { Count: > 0 }) return false;
        static IEnumerable<(DateOnly, SessionType, double)> Asked(TrainingPlan plan, DateOnly from, DateOnly to) =>
            plan.Weeks.SelectMany(w => w.Sessions).Where(s => s.Date >= from && s.Date <= to).Select(s => (s.Date, s.Type, s.DistanceKm));
        return breaks.Any(b => b.From <= to && b.Back > from) || !Asked(written, from, to).SequenceEqual(Asked(Apply(written, breaks), from, to));
    }

    /// <summary>What the runner had built up to before a day: their biggest week and longest run of the last few.</summary>
    public static (double WeekKm, double LongestKm)? Before(TrainingPlan plan, DateOnly from)
    {
        ArgumentNullException.ThrowIfNull(plan);
        // The Monday after the last whole week before the break.
        var end = from.AddDays(-(((int)from.DayOfWeek + 6) % 7));
        return TrainingPlanGenerator.ReallyBefore(plan, end, 2, w => w.PlannedKm, change => change.FromKm) is { } weekKm
            && TrainingPlanGenerator.ReallyBefore(plan, end, 3, w => w.Sessions.Where(IsRun).Select(s => s.DistanceKm).DefaultIfEmpty().Max(), change => change.FromLongRunKm) is { } longestKm
                ? (weekKm, longestKm) : null;
    }

    // Enough of the runs need a real distance before what they ran says more than what was planned.
    private const double ReliableShare = 0.8;
    private const double LeastFitnessShare = 0.4;

    /// <summary>
    /// How much of the planned distance someone has really been running. 1 when too few of their runs have a distance to say, and
    /// never more than 1: a break isn't the time to add any.
    /// </summary>
    public static double FitnessShare(IReadOnlyList<RunEvidence> recent, double extraKm)
    {
        ArgumentNullException.ThrowIfNull(recent);
        static double? Ran(RunEvidence e) => e.CheckIn?.Status == CheckInStatus.Skipped ? 0 : e.CheckIn?.DistanceKm ?? e.RecordedKm;
        var plannedKm = recent.Sum(e => e.Session.DistanceKm);
        if (plannedKm <= 0 || recent.Count(e => Ran(e) is not null) < recent.Count * ReliableShare) return 1;
        return Math.Round(Math.Clamp((recent.Sum(e => Ran(e) ?? 0) + extraKm) / plannedKm, LeastFitnessShare, 1), 2);
    }

    private static bool IsRun(PlannedSession s) => SessionCheckIn.IsCheckable(s.Type);

    private static bool IsLong(SessionType type) => type is SessionType.LongRun or SessionType.LongRunFastFinish or SessionType.LongRunRacePace or SessionType.MediumLongRun;

    private static bool IsQuality(SessionType type) => LifeHappens.IsHard(type) && !IsLong(type);

    private static TrainingPlan Away(TrainingPlan plan, TrainingBreak rest) => plan with
    {
        Weeks = [.. plan.Weeks.Select(week =>
        {
            if (week.StartDate >= rest.Back || week.StartDate.AddDays(7) <= rest.From) return week;
            var away = week.Sessions.Where(s => rest.Clears(s.Date) && s.Type != SessionType.Race && !s.IsEvent).ToList();
            var others = week.Sessions.Except(away).ToList();
            // Nothing new is ever asked for on a day that has gone.
            var kept = rest.IsRecovery ? [] : WhileAway(plan, week, rest, [.. away.Where(s => !rest.WasOver(s.Date))]);
            return away.Count == 0 && kept.Count == 0 ? week : week with { Sessions = [.. others.Concat(kept).OrderBy(s => s.Date)] };
        })],
    };

    private static List<PlannedSession> WhileAway(TrainingPlan plan, PlanWeek week, TrainingBreak rest, List<PlannedSession> away)
    {
        var runs = away.Where(IsRun).OrderBy(s => s.Date).ToList();
        switch (rest.Activity)
        {
            case BreakActivity.LightRunning:
                // First, middle and last, so there's a day off between them.
                var few = runs.Count <= LightRunsPerWeek ? runs : [runs[0], runs[runs.Count / 2], runs[^1]];
                return [.. few.Select(s => Easy(plan, s, Math.Min(s.DistanceKm, LightRunKm)))];

            case BreakActivity.MaintainFitness:
                var key = runs.FirstOrDefault(s => IsQuality(s.Type));
                return [.. away.Where(s => s.Type == SessionType.Strength),
                    .. runs.Select(s => s == key ? s : Shorter(plan, s, s.DistanceKm * MaintainShare, keepHard: false))];

            case BreakActivity.Flexible when rest.Days is { Count: > 0 } days && runs.Count > 0:
                var free = Enumerable.Range(0, 7).Select(week.StartDate.AddDays).Where(d => rest.Clears(d) && !rest.WasOver(d) && days.Contains(d.DayOfWeek)
                    // Nothing extra on the day of another race, or the day before it.
                    && !week.Sessions.Any(s => s.IsEvent && (s.Date == d || s.Date == d.AddDays(1)))).ToList();
                var chosen = free.OrderBy(d => runs.Any(r => r.Date == d) ? 0 : 1).ThenBy(d => d).Take(runs.Count).Order();
                var km = Math.Min(FlexibleRunKm, runs.Average(r => r.DistanceKm));
                return [.. chosen.Select(d => Easy(plan, runs[0] with { Date = d }, km))];

            default:
                return [];
        }
    }

    /// <summary>What someone comes back to after a break in version 5, and how.</summary>
    /// <param name="Before">The biggest week and longest run they had before it.</param>
    /// <param name="Since">When they came back from the first of the breaks they were still on the way back from as this one began, if any.</param>
    private sealed record Return((double WeekKm, double LongestKm) Before, WayBack Way, DateOnly Back, double FitnessShare, DateOnly? Since = null)
    {
        /// <summary>How far back they are by a day, as a share of what they did before.</summary>
        public double ShareBy(DateOnly day) => Way.StartShare + Way.WeeklyStep * ((day.DayNumber - Back.DayNumber) / 7);
    }

    /// <summary>
    /// Another break while still on the way back from the one before it carries on from there, towards what the runner did before
    /// both. The weeks in between are light because of that break, so they don't say what the runner can get back to. Null when
    /// they were away before training had begun: there's nothing to come back to, and the first weeks are gentle already.
    /// </summary>
    private static Return? ReturnTo(TrainingPlan asPlanned, TrainingBreak rest, TrainingBreak first, WayBack way, TrainingBreak? earlier, Return? last)
    {
        if ((Before(asPlanned, first.From) ?? FirstWeeks(asPlanned, first, rest)) is not { } recent) return null;
        // A few days off cost nothing by themselves, whatever the reason.
        if (way.Kind == BreakReturn.Resume) way = way with { StartShare = 1, WeeklyStep = 0 };
        if (last is not null)
        {
            var had = (WeekKm: last.Before.WeekKm * last.FitnessShare, LongestKm: last.Before.LongestKm * last.FitnessShare);
            var share = last.ShareBy(first.From);
            return share < 1
                ? new(had, way with { StartShare = way.StartShare * share, WeeklyStep = way.WeeklyStep > 0 ? way.WeeklyStep : last.Way.WeeklyStep }, rest.Back, rest.FitnessShare, last.Since ?? last.Back)
                : new((Math.Max(had.WeekKm, recent.WeekKm), Math.Max(had.LongestKm, recent.LongestKm)), way, rest.Back, rest.FitnessShare);
        }

        // Soon after a break the plan was rebuilt for, or one before training began, this week as it's planned says more.
        if (earlier is not null && first.From.DayNumber - earlier.Back.DayNumber <= WeeksToGoBy * 7
            && asPlanned.Weeks.FirstOrDefault(w => w.StartDate <= first.From && w.StartDate.AddDays(7) > first.From) is { } week)
        {
            var runs = week.Sessions.Where(IsRun).Select(s => s.DistanceKm).DefaultIfEmpty().ToList();
            recent = (Math.Max(recent.WeekKm, runs.Sum()), Math.Max(recent.LongestKm, runs.Max()));
        }

        return new(recent, way, rest.Back, rest.FitnessShare);
    }

    /// <summary>Away for a week or more of the plan's first: what its first weeks asked for stands in for what they did before it.</summary>
    private static (double WeekKm, double LongestKm)? FirstWeeks(TrainingPlan asPlanned, TrainingBreak first, TrainingBreak rest)
    {
        if (rest.Back.DayNumber - Math.Max(first.From.DayNumber, asPlanned.StartDate.DayNumber) < 7) return null;
        var weeks = asPlanned.Weeks.Take(2).Select(w => w.Sessions.Where(IsRun).Select(s => s.DistanceKm).DefaultIfEmpty().ToList()).ToList();
        return weeks.Max(w => w.Sum()) is > 0 and var weekKm ? (weekKm, weeks.Max(w => w.Max())) : null;
    }

    // How many weeks back Before looks.
    private const int WeeksToGoBy = 3;

    /// <summary>
    /// Seven days at a time from the day they're back, so a return mid-week is held to the same limit as one on a Monday.
    /// </summary>
    private static TrainingPlan ComeBack(TrainingPlan plan, TrainingBreak rest, WayBack way, (double WeekKm, double LongestKm) before, DateOnly until, bool scale, bool growsFromReal = false)
    {
        var changed = new Dictionary<PlannedSession, PlannedSession?>(ReferenceEqualityComparer.Instance);
        var all = plan.Weeks.SelectMany(w => w.Sessions).Where(s => s.Date >= rest.Back && s.Date < until && !s.IsEvent).OrderBy(s => s.Date).ToList();
        var easyUntil = way.Kind == BreakReturn.Resume && !rest.IsRecovery
            ? all.FirstOrDefault(IsRun)?.Date.AddDays(1) ?? rest.Back : rest.Back.AddDays(way.EasyDays);
        var shortRuns = all.Where(IsRun).Take(way.ShortRuns).ToHashSet<PlannedSession>(ReferenceEqualityComparer.Instance);

        for (var week = 0; rest.Back.AddDays(7 * week) < until; week++)
        {
            var start = rest.Back.AddDays(7 * week);
            var block = all.Where(s => s.Date >= start && s.Date < start.AddDays(7)).ToList();
            var runs = block.Where(IsRun).Select(s => (Written: s, Now: shortRuns.Contains(s) ? Easy(plan, s, Math.Min(s.DistanceKm, LifeHappens.ComebackCapKm))
                : s.Date < easyUntil && LifeHappens.IsHard(s.Type) ? Shorter(plan, s, s.DistanceKm, keepHard: false) : s)).ToList();
            if (scale && (way.Kind != BreakReturn.Resume || growsFromReal && way.StartShare < 1))
            {
                var share = Share(way, week) * rest.FitnessShare;
                runs = Fit(plan, runs, before.WeekKm * share, growsFromReal && share > 1 ? double.MaxValue : before.LongestKm * Math.Min(1.1, share));
            }

            foreach (var (written, now) in runs) if (!ReferenceEquals(written, now)) changed[written] = now;
            // Strength waits a week after illness or injury.
            if (rest.IsRecovery && week == 0) foreach (var strength in block.Where(s => s.Type == SessionType.Strength)) changed[strength] = null;
        }

        return changed.Count == 0 ? plan : plan with
        {
            Weeks = [.. plan.Weeks.Select(w => w.Sessions.Any(changed.ContainsKey)
                ? w with { Sessions = [.. w.Sessions.Select(s => changed.TryGetValue(s, out var now) ? now : s).OfType<PlannedSession>()] } : w)],
        };
    }

    /// <summary>
    /// Version 5: after the way back, each week grows by at most a tenth over the biggest one really in the plan and the long run
    /// by its normal step, so neither jumps to what was written nor stays where the break left it. The taper comes down from
    /// the weeks since the break by as much as it was written to.
    /// </summary>
    /// <param name="peakKm">The biggest week the taper was written to come down from.</param>
    /// <param name="earlier">The biggest whole week since the breaks before this one, and as it was written. The taper goes by it when no whole week follows this one.</param>
    private static (TrainingPlan Plan, (double Km, double WrittenKm) Since) GrowFromReal(TrainingPlan written, TrainingPlan plan, TrainingBreak rest,
        Return from, DateOnly until, (double Km, double WrittenKm) earlier, double peakKm)
    {
        var (reachedKm, longestKm) = (from.Before.WeekKm * rest.FitnessShare, from.Before.LongestKm * rest.FitnessShare);
        var (sinceKm, writtenSinceKm, longSinceKm) = (0.0, 0.0, 0.0);
        var weeks = plan.Weeks.ToList();
        for (var i = 0; i < weeks.Count; i++)
        {
            var week = weeks[i];
            // Where the way back has them by this week, or the most they ran in part of a week since, if that's more.
            double NowKm(DateOnly since) => weeks.Take(i).Where(w => w.Phase is not (TrainingPhase.Taper or TrainingPhase.RaceWeek))
                .Select(w => w.Sessions.Where(s => IsRun(s) && s.Date >= since).Sum(s => s.DistanceKm)).Append(reachedKm * Math.Min(1, from.ShareBy(week.StartDate))).Max();
            if (week.StartDate.AddDays(7) <= rest.Back || week.StartDate >= until) continue;
            var askedKm = written.Weeks[i].Sessions.Where(IsRun).Sum(s => s.DistanceKm);
            var isBuilding = week.Phase is not (TrainingPhase.Taper or TrainingPhase.RaceWeek);
            // An easier week is easier than the ones they've had since, not than the ones that were written.
            var fullKm = sinceKm > 0 ? sinceKm : earlier.Km;
            var isLighter = week.IsCutback && fullKm > 0;
            var mostKm = isLighter ? fullKm * TrainingPlanGenerator.CutbackFactor
                : isBuilding ? reachedKm * (1 + GrowthPastBefore)
                : writtenSinceKm > 0 ? askedKm * Math.Min(1, sinceKm / writtenSinceKm)
                : Math.Min(reachedKm * (1 + GrowthPastBefore), earlier.WrittenKm > 0 ? askedKm * Math.Min(1, earlier.Km / earlier.WrittenKm)
                    // No whole week since either break: the taper comes down from where they are now, by as much as it was written to.
                    : from.Since is { } since && peakKm > 0 ? askedKm * Math.Min(1, NowKm(since) / peakKm) : double.MaxValue);
            // What they ran earlier in the week of the break is part of that week, though the days left always keep their share of it.
            if (week.StartDate < rest.From)
            {
                var ranKm = week.Sessions.Where(s => IsRun(s) && s.Date < rest.From).Sum(s => s.DistanceKm);
                mostKm = Math.Max(mostKm - ranKm, mostKm * (week.StartDate.AddDays(7).DayNumber - rest.Back.DayNumber) / 7);
            }

            var runs = Fit(plan, [.. week.Sessions.Where(s => IsRun(s) && s.Date >= rest.Back && s.Date < until).Select(s => (s, s))],
                mostKm, isLighter && longSinceKm > 0 ? longSinceKm * TrainingPlanGenerator.CutbackFactor : TrainingPlanGenerator.LongestNextKm(longestKm), easyFirst: true);
            // The runs before the break count towards its week, so only a week after it is judged on its own.
            if (week.StartDate >= rest.Back) runs = HalfTheWeek(plan, runs, mostKm);
            var now = runs.ToDictionary<(PlannedSession Written, PlannedSession Now), PlannedSession, PlannedSession>(r => r.Written, r => r.Now, ReferenceEqualityComparer.Instance);
            weeks[i] = week = week with { Sessions = [.. week.Sessions.Select(s => now.TryGetValue(s, out var changed) ? changed : s)] };
            // A week they were partly away for says nothing about what they can run.
            if (!isBuilding || week.StartDate < rest.Back || week.StartDate.AddDays(7) > until) continue;
            var km = runs.Sum(r => r.Now.DistanceKm);
            (reachedKm, sinceKm, writtenSinceKm) = (Math.Max(reachedKm, km), Math.Max(sinceKm, km), Math.Max(writtenSinceKm, askedKm));
            var longKm = runs.Where(r => IsLong(r.Now.Type)).Select(r => r.Now.DistanceKm).DefaultIfEmpty().Max();
            (longestKm, longSinceKm) = (Math.Max(longestKm, longKm), Math.Max(longSinceKm, longKm));
        }

        return (plan with { Weeks = weeks }, (Math.Max(earlier.Km, sinceKm), Math.Max(earlier.WrittenKm, writtenSinceKm)));
    }

    private static double Share(WayBack way, int week)
    {
        var share = way.StartShare + way.WeeklyStep * week;
        if (share <= 1) return share;
        var weeksToBefore = (int)Math.Ceiling((1 - way.StartShare) / way.WeeklyStep - 1e-9);
        return Math.Pow(1 + GrowthPastBefore, week - weeksToBefore);
    }

    // How much of their length easy runs keep before the long run shortens too.
    private const double EasyRunsKeepShare = 0.65;

    /// <summary>Holds seven days to <paramref name="limitKm"/>. Easy and long runs shorten first; if that isn't enough, the hard session becomes easy.</summary>
    private static List<(PlannedSession Written, PlannedSession Now)> Fit(TrainingPlan plan, List<(PlannedSession Written, PlannedSession Now)> runs, double limitKm, double longestKm, bool easyFirst = false)
    {
        runs = [.. runs.Select(r => IsLong(r.Now.Type) && r.Now.DistanceKm > longestKm ? (r.Written, Shorter(plan, r.Now, longestKm, keepHard: true)) : r)];
        var total = runs.Sum(r => r.Now.DistanceKm);
        if (total <= limitKm + 0.05) return runs;
        if (easyFirst && EasyFirst(plan, runs, limitKm) is { } eased) return eased;
        var hardKm = runs.Where(r => IsQuality(r.Now.Type)).Sum(r => r.Now.DistanceKm);
        var othersKm = total - hardKm;
        var ratio = othersKm > 0 ? (limitKm - hardKm) / othersKm : 0;
        var keepHard = ratio >= 0.5;
        // Runs have a shortest length, so with little easy running the hard session has to give way too (version 5).
        if (easyFirst && keepHard && runs.Sum(r => IsQuality(r.Now.Type) ? r.Now.DistanceKm : Rounded(r.Now.DistanceKm * ratio, r.Now.DistanceKm)) > limitKm + 0.05) keepHard = false;
        if (!keepHard) ratio = limitKm / total;
        return [.. runs.Select(r => IsQuality(r.Now.Type) && keepHard ? r : (r.Written, Shorter(plan, r.Now, r.Now.DistanceKm * ratio, keepHard: false)))];
    }

    /// <summary>The week held to its limit by shorter easy runs, then a shorter long run; null when that asks too much of either.</summary>
    private static List<(PlannedSession Written, PlannedSession Now)>? EasyFirst(TrainingPlan plan, List<(PlannedSession Written, PlannedSession Now)> runs, double limitKm)
    {
        static bool IsEasy(PlannedSession s) => !IsQuality(s.Type) && !IsLong(s.Type);
        var easyKm = runs.Where(r => IsEasy(r.Now)).Sum(r => r.Now.DistanceKm);
        var overKm = runs.Sum(r => r.Now.DistanceKm) - limitKm;
        if (easyKm > 0)
        {
            var ratio = Math.Max(EasyRunsKeepShare, 1 - overKm / easyKm);
            runs = [.. runs.Select(r => IsEasy(r.Now) ? (r.Written, Shorter(plan, r.Now, r.Now.DistanceKm * ratio, keepHard: false)) : r)];
            overKm = runs.Sum(r => r.Now.DistanceKm) - limitKm;
        }

        if (overKm <= 0.05) return runs;
        var at = runs.FindIndex(r => IsLong(r.Now.Type) && r.Now.Type != SessionType.MediumLongRun);
        if (at < 0 || runs[at].Now.DistanceKm - overKm < runs[at].Now.DistanceKm * EasyRunsKeepShare) return null;
        runs[at] = (runs[at].Written, Shorter(plan, runs[at].Now, runs[at].Now.DistanceKm - overKm, keepHard: true));
        return runs;
    }

    /// <summary>Holds the long run to half of what the seven days add up to. Easy runs take back what room that leaves, so the week can go on growing.</summary>
    private static List<(PlannedSession Written, PlannedSession Now)> HalfTheWeek(TrainingPlan plan, List<(PlannedSession Written, PlannedSession Now)> runs, double limitKm)
    {
        var at = runs.FindIndex(r => IsLong(r.Now.Type) && r.Now.Type != SessionType.MediumLongRun);
        var othersKm = at < 0 ? 0 : runs.Sum(r => r.Now.DistanceKm) - runs[at].Now.DistanceKm;
        if (at >= 0 && othersKm > 0 && runs[at].Now.DistanceKm > othersKm)
        {
            // Half a kilometre at a time to the shortest easy run, matched by the long run.
            while (othersKm < runs[at].Now.DistanceKm && 2 * othersKm + 1 <= limitKm + 0.05
                && runs.Where(r => !IsQuality(r.Now.Type) && !IsLong(r.Now.Type) && r.Now.DistanceKm + 0.5 <= r.Written.DistanceKm)
                    .OrderBy(r => r.Now.DistanceKm).FirstOrDefault() is { Written: { } easy, Now: { } now })
            {
                runs[runs.FindIndex(r => ReferenceEquals(r.Written, easy))] = (easy, Shorter(plan, easy, now.DistanceKm + 0.5, keepHard: false));
                othersKm += 0.5;
            }

            runs[at] = (runs[at].Written, Shorter(plan, runs[at].Now, othersKm, keepHard: true));
        }

        return runs;
    }

    private static WorkoutBuilder Workouts(TrainingPlan plan, PlannedSession s) => new(plan.Category, plan.Paces, plan.RaceDistance, runWalk: s.RunWalk is not null, recoveryMaxKm: Math.Max(WorkoutBuilder.UsualRecoveryMaxKm, s.DistanceKm));

    private static double Rounded(double km, double most) => Math.Min(most, Math.Max(Math.Min(ShortestRunKm, most), Math.Floor(km * 2) / 2));

    private static PlannedSession Easy(TrainingPlan plan, PlannedSession s, double km) =>
        s.Type is SessionType.Easy or SessionType.Recovery && Math.Abs(km - s.DistanceKm) < 0.01 ? s
            : Workouts(plan, s).Easy(s.Date, s.Type == SessionType.Recovery ? SessionType.Recovery : SessionType.Easy, Rounded(km, s.DistanceKm));

    /// <summary>The same run, shorter. A long run stays one; anything fast in it goes, unless <paramref name="keepHard"/> and its length allows.</summary>
    private static PlannedSession Shorter(TrainingPlan plan, PlannedSession s, double km, bool keepHard)
    {
        var to = Rounded(km, s.DistanceKm);
        if (Math.Abs(to - s.DistanceKm) < 0.01 && (keepHard || !LifeHappens.IsHard(s.Type) || s.Type is SessionType.LongRun or SessionType.MediumLongRun)) return s;
        return s.Type switch
        {
            SessionType.MediumLongRun => Workouts(plan, s).MediumLong(s.Date, to),
            _ when IsLong(s.Type) => Workouts(plan, s).Long(s.Date, SessionType.LongRun, to),
            SessionType.Shakeout or SessionType.EasyWithStrides => Workouts(plan, s).Easy(s.Date, SessionType.Easy, to),
            _ => Easy(plan, s, to),
        };
    }

    /// <summary>Checks a break before it's saved.</summary>
    public static void EnsureValid(TrainingBreak rest, DateOnly raceDate, IEnumerable<TrainingBreak> others)
    {
        ArgumentNullException.ThrowIfNull(rest);
        ArgumentNullException.ThrowIfNull(others);
        if (!Enum.IsDefined(rest.Reason) || !Enum.IsDefined(rest.Activity)) throw new DomainException("Choose a reason and what you'd like to do while you're away.");
        if (rest.Length < 1) throw new DomainException("Choose a return date after your break starts.");
        if (rest.Length > MaxLengthDays) throw new DomainException("A break can last up to six months. For longer, start a new plan when you're back.");
        if (rest.Back > raceDate) throw new DomainException("Your race falls during this break. Choose an earlier return date, or a new race.");
        if (rest.Activity == BreakActivity.Flexible && rest.Days is not { Count: > 0 }) throw new DomainException("Choose at least one day you can run.");
        if (rest.Days is { } days && (days.Any(d => !Enum.IsDefined(d)) || days.Distinct().Count() != days.Count)) throw new DomainException("Choose each day once.");
        if (rest.IsRecovery && rest.Activity != BreakActivity.Rest) throw new DomainException("Rest completely while you're ill or injured. You can come back early if you recover sooner.");
        if (others.Any(o => o.Id != rest.Id && o.From < rest.Back && rest.From < o.Back)) throw new DomainException("This overlaps another break. Change that one instead.");
    }
}
