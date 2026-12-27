using StartLine.Domain.Coaching;
using StartLine.Domain.Running;

namespace StartLine.Domain.Plans;

/// <summary>How big an ask a goal is for this runner, in the time there is. Easiest first, so a bigger one is a bigger ask.</summary>
public enum GoalFeasibility
{
    /// <summary>Nothing recent and timed to judge it by.</summary>
    InsufficientEvidence,

    /// <summary>What the runner could already race.</summary>
    Comfortable,

    /// <summary>Within half of what training usually brings.</summary>
    Realistic,

    /// <summary>Needs most of what training usually brings.</summary>
    Ambitious,

    /// <summary>Needs more than training usually brings in this time.</summary>
    Aggressive,

    /// <summary>Well past it.</summary>
    BigReach,
}

public enum GoalFactorKind { Speed, WeeklyDistance, Endurance, RaceExperience, PreparationTime, Consistency }

public enum GoalFactorLevel { NeedsWork, Developing, Good, Strong }

/// <summary>One part of the runner's preparation. A part nothing is known about is left out, never guessed.</summary>
public sealed record GoalFactor(GoalFactorKind Kind, GoalFactorLevel Level);

public sealed record GoalOption(TimeSpan Goal, GoalFeasibility Feasibility);

/// <summary>How the goal looked from a week onwards, until the next step.</summary>
public sealed record GoalStep(DateOnly From, GoalFeasibility Feasibility);

/// <summary>
/// The one scale every goal is judged on: the share it asks for of what training usually brings in the time left. The same
/// scale decides <see cref="GoalVerdict"/>, so a plan, its options and the next plan's goals never contradict each other.
/// </summary>
public static class GoalCheck
{
    /// <summary>Weeks of building that earn a runner's whole gain; fewer earn a share of it.</summary>
    public const int FullBuildWeeks = 12;

    public const double RealisticShareOfGain = 0.5;
    public const double AmbitiousShareOfGain = 1.0;
    public const double AggressiveShareOfGain = 1.75;

    /// <summary>However little time is left, a goal this close to today's fitness is never called a big reach.</summary>
    public const double NeverABigReach = 0.02;

    /// <summary>A result under this says little about a marathon, however fast it was.</summary>
    public const double FarEnoughForAMarathonKm = 10;

    /// <summary>How much of its race time a full build can take off, by experience. A newer runner has more to gain.</summary>
    public static double FullGain(Experience experience) => experience switch
    {
        Experience.New => 0.08,
        Experience.Experienced => 0.03,
        _ => 0.05,
    };

    public static double Gain(Experience experience, int buildWeeks) => FullGain(experience) * Math.Clamp(buildWeeks / (double)FullBuildWeeks, 0, 1);

    /// <param name="fitness">What the runner could race today.</param>
    /// <param name="gain">The share of that time training can still take off.</param>
    /// <param name="atLeast">The least it can be called, when something other than pace holds the runner back.</param>
    public static GoalFeasibility Classify(TimeSpan fitness, TimeSpan goal, double gain, GoalFeasibility atLeast = GoalFeasibility.Comfortable)
    {
        var need = (fitness.TotalSeconds - goal.TotalSeconds) / fitness.TotalSeconds;
        var share = need <= 0 ? 0 : gain <= 0.001 ? double.PositiveInfinity : need / gain;
        var by = need <= 0 ? GoalFeasibility.Comfortable
            : share <= RealisticShareOfGain ? GoalFeasibility.Realistic
            : share <= AmbitiousShareOfGain ? GoalFeasibility.Ambitious
            : share <= AggressiveShareOfGain || need <= NeverABigReach ? GoalFeasibility.Aggressive
            : GoalFeasibility.BigReach;
        return by < atLeast ? atLeast : by;
    }

    /// <summary>
    /// Goals to weigh up around the runner's own: the hardest round time of each kind, slowest first, so each row is a
    /// different size of ask. The runner's own goal always stands for its kind.
    /// </summary>
    public static IReadOnlyList<GoalOption> Options(Distance race, TimeSpan fitness, double gain, GoalFeasibility atLeast = GoalFeasibility.Comfortable, TimeSpan? own = null)
    {
        ArgumentNullException.ThrowIfNull(race);
        var step = StepSeconds(race);
        var options = new Dictionary<GoalFeasibility, TimeSpan>();
        // From a little slower than today, one round time at a time, until the first big reach.
        for (var seconds = Math.Ceiling(fitness.TotalSeconds * 1.02 / step) * step; seconds > fitness.TotalSeconds * 0.6; seconds -= step)
        {
            var goal = TimeSpan.FromSeconds(seconds);
            var kind = Classify(fitness, goal, gain, atLeast);
            if (kind == GoalFeasibility.BigReach)
            {
                options[kind] = goal;
                break;
            }

            options[kind] = goal;
        }

        // Round times can step right over a small realistic gain, and that's the goal most runners should see first.
        var fine = race.Kilometres <= 12 ? 10 : 60;
        var realistic = TimeSpan.FromSeconds(Math.Ceiling(fitness.TotalSeconds * (1 - (gain * RealisticShareOfGain)) / fine) * fine);
        if (!options.ContainsKey(GoalFeasibility.Realistic) && Classify(fitness, realistic, gain, atLeast) == GoalFeasibility.Realistic) options[GoalFeasibility.Realistic] = realistic;

        if (own is { } mine) options[Classify(fitness, mine, gain, atLeast)] = mine;
        else options.Remove(GoalFeasibility.Comfortable);
        if (own is { } mineToo && options.TryGetValue(GoalFeasibility.Comfortable, out var easy) && easy != mineToo) options.Remove(GoalFeasibility.Comfortable);
        return [.. options.OrderByDescending(o => o.Value).Select(o => new GoalOption(o.Value, o.Key))];
    }

    /// <summary>The steps runners say goals in: 30 s for a 5K, a minute for a 10K, five beyond a half.</summary>
    private static int StepSeconds(Distance race) => race.Kilometres switch { <= 6 => 30, <= 12 => 60, <= 25 => 120, _ => 300 };
}
