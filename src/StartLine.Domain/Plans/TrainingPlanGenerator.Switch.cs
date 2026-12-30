using StartLine.Domain.Common;
using StartLine.Domain.Coaching;

namespace StartLine.Domain.Plans;

/// <summary>
/// Making a plan easier or harder part-way through (version 5). The weeks before the switch stay as they were, and so do
/// every later week's date, phase and place in the cutback pattern: only the distances and sessions change. An easier plan
/// takes effect at once; a harder one climbs from the last full week, 10% at a time.
/// </summary>
public static partial class TrainingPlanGenerator
{
    private static void ValidateLevels(PlanParameters p)
    {
        if (!Enum.IsDefined(p.Level) || (p.Workouts is { } workouts && !Enum.IsDefined(workouts)))
        {
            throw new DomainException("Choose Easy, Medium or Hard.");
        }

        if (p.Switch is { } change
            && (change.From.DayOfWeek != DayOfWeek.Monday || change.FromKm is not (> 0 and <= 300) || change.FromLongRunKm is not (> 0 and <= 60) || change.FromLongRunKm > change.FromKm))
        {
            throw new DomainException("A change of level starts on a Monday, from the week and long run before it.");
        }
    }

    /// <summary>The runner's rebuild and change of level, each on the plan so far, in the order they happened. On the same Monday the rebuild has the last word.</summary>
    private static TrainingPlan WithChanges(
        PlanParameters p, TrainingPlan plan, PlanProfile profile, PlanShape shape, Func<DateOnly, WorkoutBuilder> workoutsFor, WeekLayout layout)
    {
        var change = HasLevels(p) ? p.Switch : null;
        var switchesLast = change is not null && p.Replan is { } replan && change.From > FirstMondayOnOrAfter(replan.From);
        if (change is not null && !switchesLast)
        {
            plan = Switched(p, change, plan, profile, shape, workoutsFor, layout);
        }

        if (p.Replan is { } rebuild)
        {
            plan = Replanned(p, rebuild, plan, profile, shape, workoutsFor, layout);
        }

        return switchesLast ? Switched(p, change!, plan, profile, shape, workoutsFor, layout) : plan;
    }

    private static bool IsBuilding(PlanWeek week) => week.Phase is TrainingPhase.Base or TrainingPhase.Build or TrainingPhase.Peak;

    private static TrainingPlan Switched(
        PlanParameters p, PlanSwitch change, TrainingPlan plan, PlanProfile profile, PlanShape shape, Func<DateOnly, WorkoutBuilder> workoutsFor, WeekLayout layout)
    {
        var ahead = plan.Weeks.Where(w => w.StartDate >= change.From).ToList();
        if (ahead.Count == 0 || ahead[0].StartDate != change.From || !IsBuilding(ahead[0]))
        {
            // The race or start day has moved since, so there is nothing left for the change to start from.
            return plan;
        }

        var before = plan.Weeks.Where(w => w.StartDate < change.From).ToList();
        var building = ahead.Count(IsBuilding);
        shape = shape with { Cutbacks = ahead.Take(building).Index().Where(w => w.Item.IsCutback).Select(w => w.Index).ToHashSet() };

        var levelKm = Math.Max(LevelPeakKm(p, profile), p.CurrentWeeklyKm ?? 0);
        var startKm = Math.Max(SmallestWeekKm(p), Math.Min(change.FromKm, levelKm));
        var volumes = Ramp(startKm, Math.Max(startKm, Math.Min(levelKm, ReachableKm(startKm, building, shape))), building, shape);
        var longRuns = LevelLongRunTrack(p, profile, workoutsFor(change.From), volumes, i => IsCutback(i, building, shape), change.FromLongRunKm);

        // Counted over the whole plan, so the race-pace long runs carry on from the ones already done.
        var allBuilding = plan.Weeks.Where(IsBuilding).ToList();
        var racePaceSteps = RacePaceSteps(p, profile, [.. allBuilding.Select(w => (w.StartDate, w.Phase))], i => allBuilding[i].IsCutback);
        var levelWeeks = new LevelWeeks(p, profile, workoutsFor, layout, Math.Max(change.FromKm, startKm), change.FromLongRunKm, change.FromLongRunKm);

        List<PlanWeek> weeks = [.. before];
        var taperKm = 0.0;
        foreach (var (i, week) in ahead.SkipLast(1).Index())
        {
            var (index, length) = PhasePosition(plan, week);
            if (i == building)
            {
                taperKm = levelWeeks.TaperFrom(volumes.Max());
            }

            var isFirst = before.Count == 0 && i == 0;
            var easyOnly = IsBuilding(week) && week.Sessions.All(s => s.Type is SessionType.Easy or SessionType.Recovery or SessionType.LongRun or SessionType.Strength) && !week.IsCutback && week.IsReplanned;
            var (built, sessions) = levelWeeks.Build(week.Phase == TrainingPhase.Taper
                ? new WeekContext(week.StartDate, taperKm * TaperFactors(plan.Weeks.Count(w => w.Phase == TrainingPhase.Taper))[index], TrainingPhase.Taper, index, 0, IsCutback: false, isFirst)
                : new WeekContext(week.StartDate, volumes[i], week.Phase, index, length <= 1 ? 1 : index / (double)(length - 1), week.IsCutback, isFirst, EasyOnly: easyOnly,
                    LongRunKm: longRuns[i], RacePaceStep: racePaceSteps[allBuilding.IndexOf(week)]));
            weeks.Add(week with { IsCutback = built.IsCutback, Sessions = sessions });
        }

        var raceWeek = ahead[^1];
        weeks.Add(raceWeek with
        {
            Sessions = RaceWeek(p, profile, workoutsFor(raceWeek.StartDate), layout, raceWeek.StartDate, levelWeeks.TaperFrom(volumes.Max()) * profile.RaceWeekFactor),
        });

        var warnings = plan.Warnings.Where(w => w.Code is not ("level-not-reached" or "long-run-time-limit" or "long-run-share" or "start-guessed" or "low-volume")).ToList();
        warnings.AddRange(LevelWarnings(p, profile, workoutsFor(change.From), [.. weeks.Skip(before.Count)], saidLowVolume: false).Where(w => w.Code != "start-guessed"));
        return plan with { Weeks = weeks, Warnings = warnings };
    }
}
