using StartLine.Domain.Coaching;
using StartLine.Domain.Running;

namespace StartLine.Domain.Plans;

/// <summary>A long run's race-pace work: <see cref="Reps"/> blocks of <see cref="Km"/> each, with easy running between.</summary>
internal sealed record RacePaceBlocks(int Reps, double Km)
{
    public double WorkKm => Reps * Km;
}

/// <summary>
/// Version 4: race-pace long runs sized to the runner, for marathons. Every other full long run in Build and Peak has blocks
/// at goal pace; the ones between, the cutbacks and the taper stay easy. The blocks climb a ladder chosen by the goal and by
/// experience, one step at a time, up to the last full week before the taper. What a week has room for caps the step, so
/// a runner on low volume gets less. Half marathons and shorter already get goal pace sized to a race near threshold, and
/// ultras train on time on feet, so those plans are the same as version 3.
/// </summary>
public static partial class TrainingPlanGenerator
{
    // Goals the ladders are chosen by, as marathon times. The bigger blocks go to faster runners, for whom the same
    // distance is less time at race pace: every ladder tops out between about 40 and 75 minutes of it.
    private static readonly TimeSpan FastMarathonGoal = new(3, 30, 0);
    private static readonly TimeSpan MiddleMarathonGoal = new(4, 0, 0);
    private static readonly TimeSpan SteadyMarathonGoal = new(4, 30, 0);

    private static readonly RacePaceBlocks[] FastLadder = [new(2, 3), new(2, 4), new(3, 4), new(3, 5)];
    private static readonly RacePaceBlocks[] MiddleLadder = [new(2, 2), new(2, 3), new(3, 3), new(3, 4)];
    private static readonly RacePaceBlocks[] SteadyLadder = [new(2, 2), new(3, 2), new(3, 3)];

    /// <summary>A new runner's, whatever the goal, and everyone's slower than <see cref="SteadyMarathonGoal"/>.</summary>
    private static readonly RacePaceBlocks[] GentleLadder = [new(2, 1), new(2, 2), new(3, 2)];

    // One long run in this many full weeks has race pace in it; the others stay easy.
    private const int RacePaceLongRunEvery = 2;

    // A build too short for the whole ladder starts at most this many steps up it, and stops short of the top instead.
    private const int MostStepsSkipped = 1;

    // The blocks never take more than this share of the long run, or of the week's distance.
    private const double RacePaceBlocksShareOfLongRun = 0.6;
    private const double RacePaceBlocksShareOfWeek = 0.25;

    private static bool HasRacePaceBlocks(PlanParameters p, PlanProfile profile) =>
        p.GeneratorVersion >= RacePaceLongRunsVersion && profile.Category == DistanceCategory.Marathon;

    private static RacePaceBlocks[] RacePaceLadder(PlanParameters p)
    {
        // Races near the marathon count as the marathon time they're worth, to the second.
        var goal = TimeSpan.FromSeconds(Math.Round(RaceTimePredictor.Predict(p.RaceDistance, p.GoalTime, Distance.Marathon).TotalSeconds));
        return p.Experience == Experience.New || goal > SteadyMarathonGoal ? GentleLadder
            : goal > MiddleMarathonGoal ? SteadyLadder
            : goal > FastMarathonGoal ? MiddleLadder
            : FastLadder;
    }

    /// <summary>
    /// Which step of the ladder each week's long run is on; null for an easy one. Counted back from the last full week, so
    /// the biggest session comes just before the taper. A step the coach eased is done next time, not jumped over.
    /// </summary>
    /// <param name="isLighter">Cutbacks and easy return weeks: always an easy long run.</param>
    private static int?[] RacePaceSteps(
        PlanParameters p, PlanProfile profile, IReadOnlyList<(DateOnly Start, TrainingPhase Phase)> weeks, Func<int, bool> isLighter)
    {
        var steps = new int?[weeks.Count];
        if (!HasRacePaceBlocks(p, profile))
        {
            return steps;
        }

        var chosen = Enumerable.Range(0, weeks.Count)
            .Where(i => weeks[i].Phase is TrainingPhase.Build or TrainingPhase.Peak && !isLighter(i))
            .Reverse().Where((_, back) => back % RacePaceLongRunEvery == 0).Reverse().ToList();
        var spare = RacePaceLadder(p).Length - chosen.Count;
        var eased = 0;
        for (var i = 0; i < chosen.Count; i++)
        {
            steps[chosen[i]] = Math.Max(0, i + Math.Min(spare, MostStepsSkipped) - eased);
            if (CallFor(p, weeks[chosen[i]].Start) is { LongRun: LongRunFormat.Easy } or { CutbackNow: true })
            {
                eased++;
            }
        }

        return steps;
    }

    // A short rehearsal in place of progression or tempo, only on full easy-long-run weeks.
    private static double PracticeKm(PlanParameters p, PlanProfile profile, WeekContext week, CoachDecision? decision)
    {
        if (!HasRacePaceBlocks(p, profile) || p.RunsPerWeek < 5 || p.Experience == Experience.New
            || p.CurrentWeeklyKm is not >= 35 || week.IsEasier || week.RacePaceStep is not null || week.LongRun is not null
            || week.DoseStep != 0 || decision is { HoldVolume: true } or { Durability: EnduranceStatus.Fading }
            || decision?.Fitness is { } fitness && fitness > p.GoalTime)
        {
            return 0;
        }

        return week.Phase switch
        {
            TrainingPhase.Base when week.IndexInPhase is 1 or 5 => 3,
            TrainingPhase.Build when week.TargetKm >= 35 => 5,
            _ => 0,
        };
    }

    /// <summary>The biggest blocks up to this step that the long run and the week have room for; null when none fit.</summary>
    private static RacePaceBlocks? RacePaceBlocksFor(PlanParameters p, int step, double longKm, double weekKm, CoachDecision? decision)
    {
        var mostKm = Math.Min(longKm * RacePaceBlocksShareOfLongRun, weekKm * RacePaceBlocksShareOfWeek);
        // Recorded fitness can lower the ladder for the reviewed week, never promote it.
        var ladder = RacePaceLadder(p);
        if (decision?.Fitness is { } fitness && fitness > p.GoalTime)
        {
            var supported = RacePaceLadder(p with { GoalTime = fitness });
            mostKm = Math.Min(mostKm, supported[Math.Min(step, supported.Length - 1)].WorkKm);
            ladder = supported;
        }

        return longKm < LongRunChoice.MinBlocksKm ? null : ladder.Take(step + 1).LastOrDefault(b => b.WorkKm <= mostKm);
    }
}
