using StartLine.Domain.Coaching;
using StartLine.Domain.Journey;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Plans;

public sealed class GoalFeasibilityTests
{
    private static readonly DateOnly Today = new(2026, 10, 8);
    private static readonly RecentResult TenKInFifty = new(Distance.TenK, TimeSpan.FromMinutes(50), new DateOnly(2026, 10, 1));

    private static PlanParameters Marathon(TimeSpan goal, IReadOnlyList<CoachDecision>? coaching = null, double weekly = 40) => new(
        Distance.Marathon, goal, new DateOnly(2027, 2, 28), Today,
        [DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Saturday, DayOfWeek.Sunday], DayOfWeek.Sunday, weekly,
        Coaching: coaching, GeneratorVersion: 3);

    private static GoalOutlook Assess(PlanParameters p, RecentResult? recent = null, DateOnly? asOf = null) =>
        TrainingPlanGenerator.AssessGoal(p, TrainingPlanGenerator.Generate(p), asOf ?? Today, recent);

    private static CoachDecision Week(int week, TimeSpan? fitness, CoachVerdict verdict = CoachVerdict.OnTrack, EnduranceStatus? endurance = EnduranceStatus.Building) =>
        CoachDecision.AsPlanned(new DateOnly(2026, 11, 2).AddDays(7 * week), verdict, CoachReason.RanAsPlanned) with { Fitness = fitness, Durability = endurance };

    [Theory]
    [InlineData(4000, GoalFeasibility.Comfortable)]
    [InlineData(3910, GoalFeasibility.Realistic)]
    [InlineData(3820, GoalFeasibility.Ambitious)]
    [InlineData(3700, GoalFeasibility.Aggressive)]
    [InlineData(3500, GoalFeasibility.BigReach)]
    public void A_goal_is_classed_by_the_share_of_the_gain_it_asks_for(int goalSeconds, GoalFeasibility expected) =>
        GoalCheck.Classify(TimeSpan.FromSeconds(4000), TimeSpan.FromSeconds(goalSeconds), 0.05).ShouldBe(expected);

    [Fact]
    public void With_no_time_left_a_goal_just_ahead_is_aggressive_and_not_a_big_reach()
    {
        GoalCheck.Classify(TimeSpan.FromSeconds(4000), TimeSpan.FromSeconds(3960), 0).ShouldBe(GoalFeasibility.Aggressive);
        GoalCheck.Classify(TimeSpan.FromSeconds(4000), TimeSpan.FromSeconds(3800), 0).ShouldBe(GoalFeasibility.BigReach);
    }

    [Fact]
    public void The_class_and_the_verdict_never_disagree()
    {
        for (var minutes = 170; minutes <= 330; minutes += 5)
        {
            var outlook = Assess(Marathon(TimeSpan.FromMinutes(minutes)), TenKInFifty);
            outlook.Verdict.ShouldBe(outlook.Feasibility switch
            {
                GoalFeasibility.Comfortable when outlook.SuggestedGoal is not null => GoalVerdict.AheadOfGoal,
                GoalFeasibility.Comfortable or GoalFeasibility.Realistic => GoalVerdict.OnTrack,
                GoalFeasibility.Ambitious => GoalVerdict.Stretch,
                _ => GoalVerdict.AtRisk,
            }, $"{minutes} minutes");
            // What it calls a more realistic goal is one it would call realistic.
            if (outlook is { Verdict: GoalVerdict.AtRisk, SuggestedGoal: { } better }) Assess(Marathon(better), TenKInFifty).Feasibility.ShouldBe(GoalFeasibility.Realistic);
        }
    }

    [Fact]
    public void Without_a_timed_result_the_time_is_not_judged_and_no_other_goals_are_offered()
    {
        var outlook = Assess(Marathon(TimeSpan.FromHours(4)));
        outlook.Feasibility.ShouldBe(GoalFeasibility.InsufficientEvidence);
        outlook.Options.ShouldBeEmpty();
        outlook.Factors.ShouldNotContain(f => f.Kind == GoalFactorKind.Speed);
        outlook.Factors.ShouldContain(f => f.Kind == GoalFactorKind.PreparationTime && f.Level == GoalFactorLevel.Good);
    }

    [Fact]
    public void Options_are_different_sizes_of_ask_and_keep_the_runners_own_goal()
    {
        for (var minutes = 170; minutes <= 330; minutes += 5)
        {
            var goal = TimeSpan.FromMinutes(minutes);
            var outlook = Assess(Marathon(goal), TenKInFifty);
            outlook.Options.ShouldContain(o => o.Goal == goal && o.Feasibility == outlook.Feasibility);
            outlook.Options.Select(o => o.Feasibility).ShouldBeUnique();
            outlook.Options.Select(o => o.Goal).ShouldBe(outlook.Options.Select(o => o.Goal).OrderByDescending(g => g));
            outlook.Options.Select(o => o.Feasibility).ShouldBe(outlook.Options.Select(o => o.Feasibility).Order(), $"{minutes} minutes");
            outlook.Options.ShouldContain(o => o.Feasibility == GoalFeasibility.Realistic);
        }
    }

    [Fact]
    public void A_fast_5_km_never_makes_a_marathon_goal_comfortable()
    {
        var fiveK = new RecentResult(Distance.FiveK, TimeSpan.FromMinutes(20), new DateOnly(2026, 10, 1));
        var outlook = Assess(Marathon(TimeSpan.FromHours(4)), fiveK);
        outlook.Feasibility.ShouldBe(GoalFeasibility.Realistic);
        outlook.Options.ShouldAllBe(o => o.Feasibility >= GoalFeasibility.Realistic);
    }

    [Fact]
    public void Long_runs_that_fall_apart_or_two_hard_weeks_make_a_goal_ambitious_but_never_out_of_reach()
    {
        var goal = new TimeSpan(3, 58, 0);
        var fitness = new TimeSpan(3, 55, 0);
        CoachDecision[] fading = [Week(0, fitness), Week(1, fitness, endurance: EnduranceStatus.Fading)];
        CoachDecision[] onceTired = [Week(0, fitness), Week(1, fitness, CoachVerdict.Struggling)];
        CoachDecision[] twiceTired = [Week(0, fitness, CoachVerdict.Struggling), Week(1, fitness, CoachVerdict.Struggling)];
        var asOf = new DateOnly(2026, 11, 9);

        Assess(Marathon(goal, fading), asOf: asOf).Feasibility.ShouldBe(GoalFeasibility.Ambitious);
        Assess(Marathon(goal, twiceTired), asOf: asOf).Feasibility.ShouldBe(GoalFeasibility.Ambitious);
        // One poor week doesn't change what the goal is.
        Assess(Marathon(goal, onceTired), asOf: asOf).Feasibility.ShouldBe(GoalFeasibility.Comfortable);
    }

    [Fact]
    public void A_goal_is_judged_again_as_the_runner_improves()
    {
        var outlook = Assess(Marathon(new TimeSpan(3, 45, 0), [Week(0, new(4, 5, 0)), Week(1, new(4, 5, 0)), Week(2, new(3, 53, 0)), Week(3, new(3, 48, 0))]), asOf: new DateOnly(2026, 11, 23));
        outlook.Steps.Select(s => s.Feasibility).ShouldBe([GoalFeasibility.Aggressive, GoalFeasibility.Ambitious, GoalFeasibility.Realistic]);
        outlook.Steps[1].From.ShouldBe(new DateOnly(2026, 11, 16));
        outlook.Feasibility.ShouldBe(GoalFeasibility.Realistic);
    }

    [Fact]
    public void After_a_marathon_the_next_milestone_is_recommended_and_training_waits_for_recovery()
    {
        var raceDay = new DateOnly(2027, 2, 21);
        var next = NextGoals.For(new(42.195, new TimeSpan(4, 7, 30), raceDay, Experience.Regular), raceDay.AddDays(1)).ShouldNotBeNull();

        next.Recommended.Goal.ShouldBe(TimeSpan.FromHours(4));
        next.Recommended.IsMilestone.ShouldBeTrue();
        next.Recommended.Feasibility.ShouldBeOneOf(GoalFeasibility.Realistic, GoalFeasibility.Ambitious);
        next.SameDistance.ShouldContain(next.Recommended);
        next.SameDistance.Select(g => g.Feasibility).ShouldBeUnique();
        next.SameDistance.ShouldAllBe(g => g.Goal < new TimeSpan(4, 7, 30));
        next.StartOn.DayOfWeek.ShouldBe(DayOfWeek.Monday);
        next.StartOn.ShouldBeGreaterThan(raceDay.AddDays(NextGoals.RecoveryDays(42.195)));
        next.Weeks.ShouldBe(16);
        next.OtherDistances.Select(g => g.DistanceKm).ShouldBe([5, 10, 21.0975]);
    }

    [Fact]
    public void A_milestone_too_far_off_is_not_recommended()
    {
        var next = NextGoals.For(new(42.195, new TimeSpan(4, 14, 50), new DateOnly(2027, 2, 21), Experience.Experienced), new DateOnly(2027, 6, 1)).ShouldNotBeNull();
        next.Recommended.IsMilestone.ShouldBeFalse();
        next.Recommended.Feasibility.ShouldBe(GoalFeasibility.Realistic);
        next.StartOn.ShouldBe(new DateOnly(2027, 6, 7));
    }

    [Fact]
    public void A_short_race_never_makes_a_marathon_look_easy_and_an_ultra_says_nothing()
    {
        var next = NextGoals.For(new(5, TimeSpan.FromMinutes(22), new DateOnly(2027, 2, 21), Experience.Regular), new DateOnly(2027, 2, 22)).ShouldNotBeNull();
        next.OtherDistances.Single(g => g.DistanceKm > 42).Feasibility.ShouldBe(GoalFeasibility.Ambitious);
        NextGoals.For(new(56, TimeSpan.FromHours(6), new DateOnly(2027, 2, 21), Experience.Regular), new DateOnly(2027, 2, 22)).ShouldBeNull();
    }

    [Theory]
    [InlineData(3, EnduranceStatus.Building, Experience.Experienced, 1.05)]
    [InlineData(5, EnduranceStatus.Building, Experience.Regular, 1.08)]
    [InlineData(5, EnduranceStatus.Unknown, Experience.Regular, 1.05)]
    [InlineData(8, EnduranceStatus.Durable, Experience.Regular, 1.08)]
    [InlineData(6, EnduranceStatus.Durable, Experience.Experienced, 1.10)]
    [InlineData(6, EnduranceStatus.Building, Experience.Experienced, 1.08)]
    [InlineData(8, EnduranceStatus.Durable, Experience.New, 1.05)]
    [InlineData(8, EnduranceStatus.Fading, Experience.Experienced, 1.03)]
    public void The_size_of_a_step_up_follows_the_runner(int strongWeeks, EnduranceStatus durability, Experience experience, double expected) =>
        WeeklyMileage.StepFor(strongWeeks, durability, experience, DistanceCategory.Marathon).ShouldBe(expected);
}
