using StartLine.Domain.Coaching;
using StartLine.Domain.Common;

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

        return switchesLast ? Rejudged(p, plan, Switched(p, change!, plan, profile, shape, workoutsFor, layout), profile, shape) : plan;
    }

    /// <summary>
    /// A rebuild's word on the goal, worked out again for the weeks a change of level after it really leaves. It's held against
    /// what the race usually needs and the runner could have reached, not the level, so choosing one doesn't move the goal.
    /// </summary>
    private static TrainingPlan Rejudged(PlanParameters p, TrainingPlan rebuilt, TrainingPlan plan, PlanProfile profile, PlanShape shape)
    {
        if (plan.ChangedLevel is null)
        {
            return plan;
        }

        var couldReachKm = Math.Max(BuildingPeakKm(rebuilt), Math.Min(UsualPeakKm(p, profile), ReachableKm(rebuilt.Weeks[0].PlannedKm, rebuilt.Weeks.Count(IsBuilding), shape)));
        var suggested = SuggestedGoal(p, profile, couldReachKm, BuildingPeakKm(plan), p.Replan!.Setback);
        return plan with
        {
            SuggestedGoal = suggested,
            Warnings = [.. plan.Warnings.Where(w => w.Code != "goal-at-risk"), .. suggested is { } goal ? new[] { GoalAtRisk(p, goal) } : []],
        };
    }

    private static bool IsBuilding(PlanWeek week) => week.Phase is TrainingPhase.Base or TrainingPhase.Build or TrainingPhase.Peak;

    private static bool HadHard(IEnumerable<PlanWeek> weeks) => weeks.Any(w => w.Sessions.Any(s => ExpectedEffort.IsHard(s.Type)));

    private static TrainingPlan Switched(
        PlanParameters p, PlanSwitch change, TrainingPlan plan, PlanProfile profile, PlanShape shape, Func<DateOnly, WorkoutBuilder> workoutsFor, WeekLayout layout)
    {
        var ahead = plan.Weeks.Where(w => w.StartDate >= change.From).ToList();
        var foundationUntil = MondayOf(p.RaceDate).AddDays(-7 * (profile.MaxWeeks - 1));
        if (ahead.Count == 0 || ahead[0].StartDate != change.From || !IsBuilding(ahead[0]) || change.From == plan.Weeks[0].StartDate || change.From <= foundationUntil)
        {
            // The race or start day has moved since, so there is nothing left for the change to start from; or the plan is still
            // in its foundation weeks, which are the same easy running at every level, so it simply is one of the new level.
            return plan;
        }

        var before = plan.Weeks.Where(w => w.StartDate < change.From).ToList();
        var building = ahead.Count(IsBuilding);
        shape = shape with { Cutbacks = ahead.Take(building).Index().Where(w => w.Item.IsCutback).Select(w => w.Index).ToHashSet() };

        // Written as if the last full week came first, so a plan that's still growing takes its next step in its first week. An
        // Easy one waits a week: someone asking for less shouldn't get more straight away.
        var topKm = TopWeekKm(p, profile);
        var startKm = Math.Max(SmallestWeekKm(p), Math.Min(change.FromKm, topKm));
        var steps = p.Level == TrainingLevel.Easy ? 0 : 1;
        var stepped = shape with { Cutbacks = shape.Cutbacks!.Select(i => i + steps).ToHashSet() };
        var reachableKm = ReachableKm(startKm, building + steps, stepped);
        var volumes = Ramp(startKm, Math.Max(startKm, Math.Min(topKm, reachableKm)), building + steps, stepped);
        var longRuns = LevelLongRunTrack(p, profile, workoutsFor(change.From), volumes, i => IsCutback(i, building + steps, stepped), change.FromLongRunKm)[steps..];
        volumes = volumes[steps..];

        // Counted over the whole plan, so the race-pace long runs carry on from the ones already done.
        var allBuilding = plan.Weeks.Where(IsBuilding).ToList();
        var racePaceSteps = RacePaceStepsFrom(p, profile, change, allBuilding);
        var hardLongRuns = HardLongRuns(p, profile, [.. allBuilding.Select(w => w.Phase)], i => allBuilding[i].IsCutback);
        var levelWeeks = new LevelWeeks(p, profile, workoutsFor, layout, Math.Max(change.FromKm, startKm), change.FromLongRunKm, change.FromLongRunKm, HadHard(before));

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
                    LongRunKm: longRuns[i], RacePaceStep: racePaceSteps[allBuilding.IndexOf(week)], HardLongRun: hardLongRuns[allBuilding.IndexOf(week)]));
            weeks.Add(week with { IsCutback = built.IsCutback, Sessions = sessions });
        }

        var raceWeek = ahead[^1];
        weeks.Add(raceWeek with
        {
            Sessions = RaceWeek(p, profile, workoutsFor(raceWeek.StartDate), layout, raceWeek.StartDate, levelWeeks.TaperFrom(volumes.Max()) * profile.RaceWeekFactor),
        });

        var warnings = plan.Warnings.Where(w => w.Code is not ("level-not-reached" or "long-run-time-limit" or "long-run-share" or "start-guessed" or "low-volume" or "hard-for-new-runner" or "hard-for-you")).ToList();
        // A rebuild has its own word on this, in the goal it suggests.
        // Judged on the weeks it really has, as there may be few left: an Easy plan at its own top is the runner's choice instead.
        var reallyKm = levelWeeks.BiggestWeekKm < topKm * NearlyThereShare ? Math.Min(reachableKm, levelWeeks.BiggestWeekKm) : reachableKm;
        var lowVolume = p.Replan is null ? LowVolume(p, profile, startKm, reallyKm, levelWeeks.BiggestWeekKm) : null;
        warnings.AddRange(lowVolume is null ? [] : [lowVolume]);
        warnings.AddRange(LevelWarnings(p, profile, workoutsFor(change.From), [.. weeks.Skip(before.Count)], reachableKm, saidLowVolume: lowVolume is not null).Where(w => w.Code != "start-guessed"));
        return plan with { Weeks = weeks, Warnings = warnings, ChangedLevel = change };
    }

    /// <summary>
    /// The race-pace ladder after a change of level. Easy workouts climb a shorter one, so the first long run on another could
    /// skip a step: each has at most what an update may start with, over the least the runner can have done by then.
    /// </summary>
    private static int?[] RacePaceStepsFrom(PlanParameters p, PlanProfile profile, PlanSwitch change, List<PlanWeek> building)
    {
        int?[] StepsOf(PlanParameters of) => RacePaceSteps(of, profile, [.. building.Select(w => (w.StartDate, w.Phase))], i => building[i].IsCutback);
        var steps = StepsOf(p);
        var easy = p with { Workouts = TrainingLevel.Easy };
        var doneKm = StepsOf(easy).Take(building.FindIndex(w => w.StartDate == change.From)).LastOrDefault(s => s is not null) is { } last
            ? RacePaceBlocksFor(easy, change.From, last, change.FromLongRunKm, change.FromKm)?.WorkKm ?? 0 : 0;
        var ladder = RacePaceLadder(p);
        for (var i = 0; i < steps.Length; i++)
        {
            if (building[i].StartDate < change.From || steps[i] is not { } step)
            {
                continue;
            }

            step = Math.Min(step, ladder.Length - 1);
            while (step > 0 && !LongRunChoice.CanEnterBlocks(ladder[step].WorkKm, doneKm))
            {
                step--;
            }

            steps[i] = step;
            doneKm = Math.Max(doneKm, ladder[step].WorkKm);
        }

        return steps;
    }
}
