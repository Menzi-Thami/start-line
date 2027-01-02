using Shouldly;
using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Coaching;

/// <summary>Another race on the way: the plan was written around it, so the weekly coach keeps its distance. Synthetic plans only.</summary>
public partial class WeeklyPlannerTests
{
    private static PrivateSession RaceOnTheWay(DateOnly date, double km = 42.195) => Run(date, SessionType.LongRunRacePace, km, PaceZone.Race, 8, "Marathon on the way") with { Event = true };

    [Fact]
    public void A_race_on_the_way_is_not_a_jump_in_training()
    {
        PrivateSession[] light = [Run(Monday.AddDays(1), SessionType.Easy, 8, PaceZone.Easy), Run(Monday.AddDays(3), SessionType.Easy, 5, PaceZone.Easy)];
        WeeklyEvidence With(PrivateSession sunday) => Evidence(FortyEight() with { Plan = Paces with { Sessions = [.. light, sunday, Run(RaceDay, SessionType.Race, 42.195, PaceZone.Race, 9, "Race")] } },
            runs: Block([38, 40, 44, 40]).Runs);
        var race = RaceOnTheWay(Monday.AddDays(6));

        TrainingBlock.JumpFactor(With(race with { Event = null })).ShouldNotBeNull();
        TrainingBlock.JumpFactor(With(race)).ShouldBeNull();
        var (proposal, limits) = Plan(With(race));
        proposal.ShouldBeNull();
        limits.NoIncrease.ShouldBeTrue();
    }

    [Fact]
    public void A_race_two_weeks_out_is_not_announced_as_too_much_distance()
    {
        var evidence = Block([38, 40, 44, 40], 48, 90, 48);
        TrainingBlock.Outlook(evidence).ShouldNotBeNull().ShouldContain("90 km");
        var race = evidence.Plan.Sessions.Single(s => s.DistanceKm == 90);
        TrainingBlock.Outlook(evidence with { Plan = evidence.Plan with { Sessions = [.. evidence.Plan.Sessions.Select(s => s == race ? s with { Event = true } : s)] } }).ShouldBeNull();
    }

    [Theory]
    [InlineData(-1, false)] // yesterday: this is the recovery week
    [InlineData(-8, true)]
    public void The_week_after_a_race_on_the_way_does_not_grow(int day, bool grows)
    {
        var week = FortyEight(longKm: 20, extra: [RaceOnTheWay(Monday.AddDays(day), 21.1)]);
        var (proposal, limits) = Plan(Evidence(week));
        limits.NoIncrease.ShouldBe(!grows);
        if (!grows) proposal.ShouldBeNull();
        else proposal.ShouldNotBeNull().WeekKmAfter.ShouldBeGreaterThan(proposal.WeekKmBefore);
    }

    [Fact]
    public void A_full_week_right_after_a_short_race_can_still_be_a_jump()
    {
        var evidence = Block([26, 26, 27, 34], 48, 48, 48);
        TrainingBlock.JumpFactor(evidence with { Plan = evidence.Plan with { Sessions = [.. evidence.Plan.Sessions, RaceOnTheWay(Monday.AddDays(-2), 10)] } }).ShouldNotBeNull();
    }

    [Fact]
    public void A_slow_race_on_the_way_does_not_make_speed_look_like_a_struggle()
    {
        var race = RaceOnTheWay(Monday.AddDays(-8), 21.1);
        var week = FortyEight(extra: [race]);
        var slow = Good(Monday.AddDays(-14)) is var good ? good with { Sessions = [.. good.Sessions, new SessionOutcome(race.Id, race.Date, race.Title, 21.1, 21.1, null, null, 117, 20)] } : null!;
        WeeklyAssessments.Assess(Evidence(week, reviews: [Good(Monday.AddDays(-7)), slow])).Speed.Status.ShouldBe(SpeedStatus.Improving);
        var trained = week.Plan with { Sessions = [.. week.Plan.Sessions.Select(s => s.Id == race.Id ? s with { Event = null } : s)] };
        WeeklyAssessments.Assess(Evidence(week with { Plan = trained }, reviews: [Good(Monday.AddDays(-7)), slow])).Speed.Status.ShouldBe(SpeedStatus.Struggling);
    }

    [Fact]
    public void The_week_around_a_race_keeps_its_distance_without_holding_back_the_runner()
    {
        var evidence = Evidence(FortyEight(extra: [RaceOnTheWay(Monday.AddDays(5), 21.1)]));
        var assessment = WeeklyAssessments.Assess(evidence);
        WeeklyPlanner.Limits(evidence, assessment).NoIncrease.ShouldBeTrue();
        WeeklyPlanner.HoldsBack(evidence, assessment).ShouldBeFalse();
    }

    [Fact]
    public void No_time_trial_is_scheduled_in_the_week_of_a_race()
    {
        Plan(Evidence(FortyEight(benchmarks: false, qualityKm: 14))).Proposal.ShouldNotBeNull().Edits.ShouldContain(e => e.After.IsTimeTrial);
        Plan(Evidence(FortyEight(benchmarks: false, qualityKm: 14, extra: [RaceOnTheWay(Monday.AddDays(5), 21.1)]))).Proposal?.Edits.ShouldNotContain(e => e.After.IsTimeTrial);
    }

    [Fact]
    public void Hard_legs_do_not_move_to_the_day_after_a_race()
    {
        // Thursday's legs are too close to Saturday's race, and Sunday is the only day left.
        var legs = Gym(Monday.AddDays(3), GymClass.Lower) with { TargetRpe = 8 };
        PrivateSession[] sessions = [Run(Monday, SessionType.Easy, 6, PaceZone.Easy), Run(Monday.AddDays(2), SessionType.Intervals, 8, PaceZone.Interval, 8, "Intervals"),
            legs, RaceOnTheWay(Monday.AddDays(5), 21.1), Run(RaceDay, SessionType.Race, 42.195, PaceZone.Race, 9, "Race")];
        var evidence = Evidence(FortyEight() with { Plan = Paces with { Sessions = sessions } });

        var edit = GymAdaptation.Suggest(evidence, WeeklyAssessments.Assess(evidence)).ShouldHaveSingleItem();
        edit.After.Date.ShouldBe(legs.Date);
        edit.After.ReducedLoad.ShouldBeTrue();

        var moved = new SessionEdit(legs.Id, legs, legs with { Date = Monday.AddDays(6) }, "Moved.");
        Should.Throw<DomainException>(() => GymAdaptation.EnsureAllowed(evidence.Plan, GymAdaptation.Applied(evidence.Plan, [moved]), moved, Monday, Today, evidence.ProtectedDates, evidence.Gym))
            .Message.ShouldContain("after a race");
    }
}
