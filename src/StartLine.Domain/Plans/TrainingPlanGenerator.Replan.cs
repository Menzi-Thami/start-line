using System.Globalization;
using StartLine.Domain.Common;

namespace StartLine.Domain.Plans;

/// <summary>
/// "Replan from here": after missed training, illness, injury or a lean spell, the weeks already run stay as they were
/// and the rest is rebuilt from a volume the runner can manage now. The race date and goal never change; every training
/// rule of a fresh plan still holds, and when the lost volume can't be won back the plan suggests a goal instead.
/// </summary>
public static partial class TrainingPlanGenerator
{
    // The setback has to cost a tenth of the peak week or more to put the goal at risk, so a plan that was thin from the
    // start (and already said so) isn't flagged again.
    private const double GoalRiskShortfall = 0.10;

    // About 2% slower for every 10% of the peak lost, never more than 10% slower in all.
    private const double GoalSlowdownPerShortfall = 0.2;
    private const double MaxGoalSlowdown = 0.10;

    /// <summary>The share of what the runner had built up to that they restart at.</summary>
    private static double RestartShare(Setback setback) => setback switch
    {
        Setback.MissedTraining => 0.8,
        Setback.Illness => 0.6,
        Setback.Injury => 0.5,
        _ => 1.0,
    };

    /// <summary>Weeks of easy running only before hard sessions come back.</summary>
    private static int EasyOnlyWeeks(Setback setback) => setback switch
    {
        Setback.Illness => 1,
        Setback.Injury => 2,
        _ => 0,
    };

    /// <summary>Fitness lost to the setback itself, on top of the lost volume, when suggesting a goal.</summary>
    private static double GoalPenalty(Setback setback) => setback switch
    {
        Setback.Illness => 0.02,
        Setback.Injury => 0.04,
        _ => 0,
    };

    private static void ValidateReplan(PlanParameters p, PlanReplan replan)
    {
        if (!Enum.IsDefined(replan.Setback))
        {
            throw new DomainException("Unknown reason for replanning.");
        }

        if (replan.From < p.Today)
        {
            throw new DomainException("A plan can't be replanned from before it was built.");
        }

        if (replan.RecentWeeklyKm is < 0 or > 300)
        {
            throw new DomainException("Last week's distance must be between 0 and 300 km.");
        }

        if (replan.Setback == Setback.Behind && replan.RecentWeeklyKm is not > 0)
        {
            throw new DomainException("Say how far you ran last week, so the plan can pick up from there.");
        }

        var restart = FirstMondayOnOrAfter(replan.From);
        if ((MondayOf(p.RaceDate).DayNumber - restart.DayNumber) / 7 + 1 < MinWeeks)
        {
            throw new DomainException("Your race is too close to rebuild the plan. Rest if you need to, then follow your taper.");
        }
    }

    private static TrainingPlan Replanned(
        PlanParameters p, PlanReplan replan, TrainingPlan original, PlanProfile profile, PlanShape shape, Func<DateOnly, WorkoutBuilder> workoutsFor, WeekLayout layout)
    {
        var replanWeek = MondayOf(replan.From);
        var restart = FirstMondayOnOrAfter(replan.From);
        var (baselineKm, lastLongKm) = (BaselineKm(original, replanWeek), LastFullLongRunKm(original, replanWeek));
        var restartKm = RestartKm(p, replan, baselineKm);

        // The weeks already run stay exactly as they were, so the history and the sessions ticked off in it survive.
        var weeks = original.Weeks.Where(w => w.StartDate < replanWeek).ToList();
        if (replanWeek < restart && original.Weeks.SingleOrDefault(w => w.StartDate == replanWeek) is { } thisWeek)
        {
            weeks.Add(thisWeek with { Sessions = RestOfThisWeek(p, replan, thisWeek, restartKm, workoutsFor(replanWeek)), IsReplanned = true });
        }

        // From the next Monday every week keeps its date, number and phase (a runner in Peak stays in Peak), but its
        // volume grows again from the restart. The cutback count restarts with it.
        var ahead = original.Weeks.Where(w => w.StartDate >= restart).ToList();
        var building = ahead.Count(w => w.Phase is TrainingPhase.Base or TrainingPhase.Build or TrainingPhase.Peak);
        var originalPeakKm = BuildingPeakKm(original);
        var peakKm = building == 0 ? restartKm : Math.Max(restartKm, Math.Min(originalPeakKm, ReachableKm(restartKm, building, shape)));
        var volumes = Ramp(restartKm, peakKm, building, shape);
        // Version 5's long run restarts from the last full one, by the same share as the week.
        var restartLongKm = lastLongKm * (replan.Setback == Setback.Behind ? Math.Min(1, restartKm / baselineKm) : RestartShare(replan.Setback));
        var levelWeeks = HasLevels(p) ? new LevelWeeks(p, profile, workoutsFor, layout, restartKm, restartLongKm, lastLongKm, HadHard(weeks)) : null;
        var longRuns = HasLevels(p)
            ? LevelLongRunTrack(p, profile, workoutsFor(restart), volumes, i => IsCutback(i, building, shape), restartLongKm)
            : LongRunTrack(p, profile, workoutsFor(restart), shape, volumes, i => IsCutback(i, building, shape));
        var taperFactors = TaperFactors(original.Weeks.Count(w => w.Phase == TrainingPhase.Taper));
        var easyOnly = EasyOnlyWeeks(replan.Setback);
        var racePaceSteps = RacePaceSteps(p, profile, [.. ahead.Take(building).Select(w => (w.StartDate, w.Phase))], i => i < easyOnly || IsCutback(i, building, shape));
        var hardLongRuns = HardLongRuns(p, profile, [.. ahead.Take(building).Select(w => w.Phase)], i => i < easyOnly || IsCutback(i, building, shape));
        var lastFullWeekKm = restartKm;
        var mileage = new CoachedMileage(UsualPeakKm(p, profile));

        for (var i = 0; i < ahead.Count - 1; i++)
        {
            var week = ahead[i];
            var (index, length) = PhasePosition(original, week);
            var context = week.Phase == TrainingPhase.Taper
                ? new WeekContext(week.StartDate, TaperFrom() * taperFactors[index], TrainingPhase.Taper, index, 0,
                    IsCutback: false, IsFirstWeek: i == 0, EasyOnly: i < easyOnly, FitToVolume: true)
                : new WeekContext(week.StartDate, volumes[i], week.Phase, index, length <= 1 ? 1 : index / (double)(length - 1),
                    IsCutback(i, building, shape), IsFirstWeek: i == 0, EasyOnly: i < easyOnly, FitToVolume: true, LongRunKm: longRuns?[i],
                    RacePaceStep: racePaceSteps[i], HardLongRun: hardLongRuns[i]);
            // The coach's calls still apply on top of the rebuild, and every rebuilt week is held to the 10% limit. A
            // version 2 rebuild that still can't fit lets the long run's track give way to the week as a last resort.
            if (levelWeeks is not null)
            {
                var (built, runs) = levelWeeks.Build(context);
                weeks.Add(new PlanWeek(week.Number, week.StartDate, week.Phase, built.IsCutback, runs, IsReplanned: true));
                continue;
            }

            var call = CallFor(p, week.StartDate);
            context = mileage.Apply(context, call, ref lastFullWeekKm);
            context = Coached(context, call, lastFullWeekKm);
            (context, var sessions) = FirstFittedWeek(p, profile, workoutsFor(week.StartDate), layout, lastFullWeekKm, call?.HoldVolume == true,
                shape.LimitsRealGrowth ? new[] { context, context with { LongRunFitsWeek = true } } : new[] { context });

            if (!context.IsCutback)
            {
                lastFullWeekKm = Kilometres(sessions);
            }

            weeks.Add(new PlanWeek(week.Number, week.StartDate, week.Phase, context.IsCutback, sessions, IsReplanned: true));
        }

        var raceWeek = ahead[^1];
        weeks.Add(new PlanWeek(raceWeek.Number, raceWeek.StartDate, TrainingPhase.RaceWeek, false,
            RaceWeek(p, profile, workoutsFor(raceWeek.StartDate), layout, raceWeek.StartDate, TaperFrom() * profile.RaceWeekFactor), IsReplanned: true));

        // The other warnings describe the plan as first built, not the rebuild.
        var warnings = original.Warnings.Where(w => w.Code == "back-to-back").ToList();
        if (replan.Setback == Setback.Injury)
        {
            warnings.Add(new("injury",
                "Start this only once you can run without pain, and see a physio if you're not sure. " +
                "If the pain comes back, stop and rest: the plan can be rebuilt again."));
        }

        var rebuiltPeakKm = weeks.Where(w => w.IsReplanned && w.Phase is TrainingPhase.Base or TrainingPhase.Build or TrainingPhase.Peak)
            .Select(w => w.PlannedKm).DefaultIfEmpty().Max();
        var suggested = building == 0 ? null : SuggestedGoal(p, profile, originalPeakKm, rebuiltPeakKm, replan.Setback);
        if (suggested is { } goal)
        {
            warnings.Add(GoalAtRisk(p, goal));
        }

        return original with { Weeks = weeks, Warnings = warnings, Replan = replan, SuggestedGoal = suggested };

        double TaperFrom() => levelWeeks?.TaperFrom(peakKm) ?? mileage.TaperFrom(peakKm, lastFullWeekKm);
    }

    private static PlanWarning GoalAtRisk(PlanParameters p, TimeSpan goal) => new("goal-at-risk",
        $"There isn't time to win back all the training you lost before race day, so {Clock(p.GoalTime)} is now a stretch. " +
        $"{Clock(goal)} is a more realistic goal. Your plan keeps your goal until you change it.");

    /// <summary>The longer long run of the two weeks before the replan week, as one may be a cutback.</summary>
    private static double LastFullLongRunKm(TrainingPlan original, DateOnly replanWeek) =>
        ReallyBefore(original, replanWeek, 2, LongestIn, change => change.FromLongRunKm) ?? LongestIn(original.Weeks[0]);

    /// <summary>What the runner had built up to: the bigger of the two weeks before the replan week, as one may be a cutback.</summary>
    private static double BaselineKm(TrainingPlan original, DateOnly replanWeek) =>
        ReallyBefore(original, replanWeek, 2, w => w.PlannedKm, change => change.FromKm) ?? original.Weeks[0].PlannedKm;

    /// <summary>
    /// The most of something in the last weeks before a day; null when there are none. After a change of level the weeks before
    /// it are written at the new one, which isn't what the runner ran, so what the change started from stands in for them.
    /// </summary>
    internal static double? ReallyBefore(TrainingPlan plan, DateOnly day, int weeks, Func<PlanWeek, double> of, Func<PlanSwitch, double> atTheChange)
    {
        var before = plan.Weeks.Where(w => w.StartDate < day && !(w.StartDate < plan.ChangedLevel?.From)).TakeLast(weeks).Select(of).ToList();
        if (plan.ChangedLevel is { } change && before.Count < weeks)
        {
            before.Add(atTheChange(change));
        }

        return before.Count > 0 ? before.Max() : null;
    }

    private static double RestartKm(PlanParameters p, PlanReplan replan, double baselineKm)
    {
        // Behind: pick up from what they really ran, never from more than the plan had reached.
        var restartKm = replan.Setback == Setback.Behind
            ? Math.Min(replan.RecentWeeklyKm ?? baselineKm, baselineKm)
            : baselineKm * RestartShare(replan.Setback);

        // Never more than 10% above what they actually ran last week, when they said.
        if (replan.Setback != Setback.Behind && replan.RecentWeeklyKm is double recent && recent > 0)
        {
            restartKm = Math.Min(restartKm, recent * MaxWeeklyIncrease);
        }

        return Math.Max(restartKm, SmallestWeekKm(p));
    }

    /// <summary>The shortest week there is: the shortest long run and the shortest run on every other day.</summary>
    private static double SmallestWeekKm(PlanParameters p) => MinLongRunKm + (p.RunsPerWeek - 1) * MinRunKm;

    /// <summary>
    /// From the replan date to Sunday: rest after illness or injury; otherwise the runs stay, but all of them easy and
    /// none longer than a restart week's easy run.
    /// </summary>
    private static List<PlannedSession> RestOfThisWeek(PlanParameters p, PlanReplan replan, PlanWeek week, double restartKm, WorkoutBuilder workouts)
    {
        var resting = replan.Setback is Setback.Illness or Setback.Injury;
        var easyKm = WorkoutBuilder.Round(Math.Clamp(restartKm / p.RunsPerWeek, MinRunKm, MaxEasyRunKm));
        return
        [
            .. week.Sessions
                .Where(s => s.Date < replan.From || !resting)
                .Select(s => s.Date < replan.From || s.Type == SessionType.Strength
                    ? s
                    : workouts.Easy(s.Date, s.Type is SessionType.Recovery or SessionType.EasyWithStrides ? s.Type : SessionType.Easy,
                        Math.Min(s.DistanceKm, easyKm))),
        ];
    }

    private static double Kilometres(List<PlannedSession> sessions) => Math.Round(sessions.Sum(s => s.DistanceKm), 1);

    /// <summary>
    /// The first of these ways of building the week that <see cref="FittedWeek"/> can hold to 10% over the last full week,
    /// each giving up more than the one before; the last if none of them fit. One way is just <see cref="FittedWeek"/>.
    /// Used by every rebuilt or coached week and by every training week of a version 2 plan.
    /// </summary>
    private static (WeekContext Context, List<PlannedSession> Sessions) FirstFittedWeek(
        PlanParameters p, PlanProfile profile, WorkoutBuilder workouts, WeekLayout layout, double lastFullWeekKm, bool hold, params WeekContext[] ways)
    {
        var context = ways[0];
        var sessions = FittedWeek(p, profile, workouts, layout, ref context, lastFullWeekKm, hold);
        foreach (var way in ways.Skip(1))
        {
            if (Kilometres(sessions) <= TenPercentLimitKm(p, lastFullWeekKm, hold))
            {
                break;
            }

            context = way;
            sessions = FittedWeek(p, profile, workouts, layout, ref context, lastFullWeekKm, hold);
        }

        return (context, sessions);
    }

    /// <summary>The most a week may add up to: 10% over the last full week (the same as it, on a hold), never below the smallest week.</summary>
    private static double TenPercentLimitKm(PlanParameters p, double lastFullWeekKm, bool hold = false) =>
        Math.Max(lastFullWeekKm * (hold ? 1 : MaxWeeklyIncrease), SmallestWeekKm(p));

    /// <summary>Where a week sits in its phase, so a rebuilt week keeps the sessions its phase rotation gave it.</summary>
    private static (int Index, int Length) PhasePosition(TrainingPlan plan, PlanWeek week)
    {
        var inPhase = plan.Weeks.Where(w => w.Phase == week.Phase).ToList();
        return (inPhase.FindIndex(w => w.StartDate == week.StartDate), inPhase.Count);
    }

    /// <summary>
    /// A slower goal when the rebuild can no longer reach the volume this race usually needs (the same test as a fresh
    /// plan's low-volume warning) and the setback is what cost it. About 2% slower per 10% of the original peak lost,
    /// plus a little after illness or injury, rounded up to 10 s (5K, 10K) or a minute. A setback with time to build
    /// back keeps the goal: a lower peak that's still enough for the race isn't worth a slower target.
    /// </summary>
    private static TimeSpan? SuggestedGoal(PlanParameters p, PlanProfile profile, double originalPeakKm, double peakKm, Setback setback)
    {
        var shortfall = Math.Max(0, 1 - peakKm / originalPeakKm);
        // Measured from the goal the runner had when they rebuilt, not the one they have now: agreeing to it once settles it.
        var from = p.ReplanGoal ?? p.GoalTime;
        if (peakKm >= UsualPeakKm(p, profile) * LowVolumeShare || shortfall < GoalRiskShortfall)
        {
            return null;
        }

        var slower = Math.Min(MaxGoalSlowdown, shortfall * GoalSlowdownPerShortfall + GoalPenalty(setback));
        var step = profile.Category is DistanceCategory.FiveK or DistanceCategory.TenK ? 10 : 60;
        var seconds = Math.Ceiling(Math.Round(from.TotalSeconds * (1 + slower)) / step) * step;
        var realistic = TimeSpan.FromSeconds(Math.Max(seconds, Math.Floor(from.TotalSeconds / step) * step + step));
        return realistic > p.GoalTime ? realistic : null;
    }

    private static string Clock(TimeSpan time) => time.TotalHours >= 1
        ? string.Create(CultureInfo.InvariantCulture, $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}")
        : string.Create(CultureInfo.InvariantCulture, $"{time.Minutes}:{time.Seconds:00}");
}
