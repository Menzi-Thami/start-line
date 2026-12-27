using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Journey;

/// <summary>The race just finished, and what the training behind it says about the runner.</summary>
public sealed record FinishedRace(double DistanceKm, TimeSpan FinishTime, DateOnly Date, Experience Experience, EnduranceStatus Durability = EnduranceStatus.Unknown);

/// <param name="IsMilestone">A time runners talk about, such as four hours for a marathon.</param>
public sealed record NextGoal(double DistanceKm, TimeSpan Goal, GoalFeasibility Feasibility, bool IsMilestone = false);

/// <param name="Recommended">The next one to train for: a milestone just ahead, else the realistic goal.</param>
/// <param name="SameDistance">Goals for the race just run, slowest first.</param>
/// <param name="OtherDistances">One goal each for the other usual distances.</param>
/// <param name="Weeks">How long a plan for the race just run usually is, once recovery is over.</param>
/// <param name="StartOn">The Monday training starts: never before recovery is over.</param>
public sealed record NextChapterGoals(NextGoal Recommended, IReadOnlyList<NextGoal> SameDistance, IReadOnlyList<NextGoal> OtherDistances, int Weeks, DateOnly StartOn);

/// <summary>
/// What to work towards after a race, judged on the same scale as a goal in a plan (<see cref="GoalCheck"/>). A first look:
/// the plan built for one judges it again, with the runner's own days and distance.
/// </summary>
public static class NextGoals
{
    private const double MarathonKm = 42.195;

    /// <summary>A milestone this little faster than the finish is already done in all but name; the next one is the goal.</summary>
    private const double AlreadyThere = 0.003;

    private static readonly double[] Distances = [5, 10, 21.0975, MarathonKm];

    /// <summary>Null when a finish says too little: an ultra, or a distance or time no plan is judged on.</summary>
    public static NextChapterGoals? For(FinishedRace race, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(race);
        if (race.DistanceKm is < 3 or > MarathonKm * 1.02 || race.FinishTime <= TimeSpan.Zero) return null;

        var weeks = WeeksFor(race.DistanceKm);
        var gain = GainFor(race, race.DistanceKm);
        var least = race.Durability == EnduranceStatus.Fading && Durability.Matters(PlanProfileCategory(race.DistanceKm)) ? GoalFeasibility.Ambitious : GoalFeasibility.Comfortable;
        var own = Distance.FromKilometres(race.DistanceKm);
        var same = GoalCheck.Options(own, race.FinishTime, gain, least)
            .Select(o => new NextGoal(race.DistanceKm, o.Goal, o.Feasibility)).ToList();
        if (same.Count == 0) return null;

        var milestone = MilestonesFor(race.DistanceKm)
            .Where(m => m.TotalSeconds < race.FinishTime.TotalSeconds * (1 - AlreadyThere))
            .Select(m => new NextGoal(race.DistanceKm, m, GoalCheck.Classify(race.FinishTime, m, gain, least), IsMilestone: true))
            .FirstOrDefault(g => g.Feasibility <= GoalFeasibility.Ambitious);
        var recommended = milestone ?? same[0];
        // The milestone stands for its own size of ask, so the list never shows two goals of one kind.
        if (milestone is not null)
            same = [.. same.Where(g => g.Feasibility != milestone.Feasibility).Append(milestone).OrderByDescending(g => g.Goal)];

        var others = Distances.Where(km => Math.Abs(km - race.DistanceKm) > race.DistanceKm * 0.05).Select(km =>
        {
            var there = Distance.FromKilometres(km);
            var fitness = RaceTimePredictor.Predict(own, race.FinishTime, there);
            var atLeast = km > race.DistanceKm && Durability.Matters(PlanProfileCategory(km))
                // Going further asks for endurance this race didn't show, most of all from a short one to a marathon.
                ? km >= MarathonKm && race.DistanceKm < GoalCheck.FarEnoughForAMarathonKm ? GoalFeasibility.Ambitious : GoalFeasibility.Realistic
                : GoalFeasibility.Comfortable;
            return GoalCheck.Options(there, fitness, GainFor(race, km), atLeast).Select(o => new NextGoal(km, o.Goal, o.Feasibility)).FirstOrDefault();
        }).OfType<NextGoal>().ToList();

        var ready = race.Date.AddDays(RecoveryDays(race.DistanceKm) + 1);
        var from = ready > today ? ready : today;
        return new(recommended, same, others, weeks, from.AddDays((8 - (int)from.DayOfWeek) % 7));
    }

    /// <summary>Recovery after a hard race at this distance, the longest the recovery plan would take.</summary>
    public static int RecoveryDays(double km)
    {
        var (rest, gentle, easy) = RecoveryGenerator.PhaseDays(RecoveryGenerator.CategoryOf(km), RecoveryEffort.AllOut);
        return rest + gentle + easy;
    }

    public static int WeeksFor(double km) => km switch { <= 6 => 8, <= 12 => 10, <= 25 => 12, _ => 16 };

    private static double GainFor(FinishedRace race, double km) =>
        GoalCheck.Gain(race.Experience, WeeksFor(km) - (km switch { <= 12 => 1, <= 25 => 2, _ => 3 }));

    private static DistanceCategory PlanProfileCategory(double km) => PlanProfile.For(Distance.FromKilometres(km)).Category;

    /// <summary>The times runners name for a distance, slowest first.</summary>
    private static TimeSpan[] MilestonesFor(double km) =>
        [.. (km switch
        {
            >= 4.8 and <= 5.2 => [40, 35, 30, 27.5, 25, 22.5, 20, 18],
            >= 9.6 and <= 10.4 => [80, 70, 60, 55, 50, 45, 40, 35],
            >= 20.5 and <= 21.7 => [180, 150, 135, 120, 110, 105, 100, 90, 80],
            >= 41 => new[] { 360, 330, 300, 285, 270, 255, 240, 225, 210, 195, 180, 165.0 },
            _ => Array.Empty<double>(),
        }).Select(TimeSpan.FromMinutes)];
}
