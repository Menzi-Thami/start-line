using Shouldly;
using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Coaching;

/// <summary>Next week judged in its block: what was really run before it and what is written after it. Synthetic plans only.</summary>
public partial class WeeklyPlannerTests
{
    /// <summary>The last four weeks as run, oldest first, before a 48 km week and the weeks given after it.</summary>
    private static WeeklyEvidence Block(double[] ran, params double[] later)
    {
        var week = FortyEight(extra: later.Select((km, i) => Run(Monday.AddDays((7 * (i + 1)) + 2), SessionType.Easy, km, PaceZone.Easy)), benchmarks: false);
        var runs = ran.SelectMany((km, i) => km == 0 ? Array.Empty<PersonalRun>() :
            [Recorded(Monday.AddDays((-7 * (4 - i)) + 2), km / 2), Recorded(Monday.AddDays((-7 * (4 - i)) + 6), km / 2)]).ToList();
        return Evidence(week, runs: runs);
    }

    [Theory]
    [InlineData(30, 0.85)]   // far ahead: 15% at most
    [InlineData(38, 0.95)]
    [InlineData(39.5, 0.98)]
    [InlineData(40, null)]   // exactly 20% up
    [InlineData(48, null)]
    public void A_written_week_far_above_recent_running_gets_a_smaller_step(double best, double? keep)
    {
        var evidence = Block([best - 2, best, best - 1, best - 2], 48, 48, 48);
        TrainingBlock.JumpFactor(evidence).ShouldBe(keep);
        var (proposal, limits) = Plan(evidence);
        if (keep is not { } factor) return;

        limits.NoIncrease.ShouldBeTrue();
        var edits = proposal.ShouldNotBeNull().Edits;
        edits.ShouldAllBe(e => e.After.Date == e.Before.Date && e.After.DistanceKm < e.Before.DistanceKm && (e.Before.Type == SessionType.Easy || e.Before.Type == SessionType.LongRun));
        edits.Single(e => e.Before.Type == SessionType.LongRun).After.DistanceKm.ShouldBe(24 * factor, 0.01);
        edits[0].Reason.ShouldContain($"written at 48 km and your biggest of the last four was {best:0} km");
        Accepted(evidence, proposal, limits);
    }

    [Fact]
    public void A_week_without_any_recorded_running_is_unknown_not_a_low_week()
    {
        var evidence = Block([30, 30, 0, 30], 60, 70, 80);
        TrainingBlock.Recent(evidence).ShouldBeNull();
        TrainingBlock.JumpFactor(evidence).ShouldBeNull();
        TrainingBlock.LighterWeekDue(evidence).ShouldBeFalse();
        TrainingBlock.Outlook(evidence).ShouldBeNull();
    }

    [Fact]
    public void A_written_lighter_week_and_the_taper_are_left_as_they_are()
    {
        var evidence = Block([30, 30, 30, 30], 48, 48, 48);
        TrainingBlock.JumpFactor(evidence with { PlannedCutback = true }).ShouldBeNull();
        var taper = evidence with { ForWeek = Monday.AddDays(49), Today = Monday.AddDays(48), Runs = [.. evidence.Runs.Select(r => r with { Date = r.Date.AddDays(49), Kilometres = 2 })] };
        TrainingBlock.JumpFactor(taper).ShouldBeNull();
        TrainingBlock.LighterWeekDue(taper).ShouldBeFalse();
        TrainingBlock.Outlook(taper).ShouldBeNull();
    }

    [Theory]
    [InlineData(new double[] { 36, 42, 46, 48 }, 48, true)]    // built for three weeks, more of the same written
    [InlineData(new double[] { 36, 42, 46, 48 }, 36, false)]   // a lighter week is written right after
    [InlineData(new double[] { 48, 48, 48, 48 }, 48, false)]   // steady, not building
    [InlineData(new double[] { 42, 48, 36, 46 }, 48, false)]   // had its lighter week
    [InlineData(new double[] { 42, 46, 48, 43.5 }, 48, false)] // an accepted lighter week, quality kept, was last week
    [InlineData(new double[] { 40, 50, 46, 42 }, 48, false)]   // coming down, not building
    public void Three_building_weeks_earn_a_lighter_one_when_none_is_written(double[] ran, double after, bool due)
    {
        var evidence = Block(ran, after, 48, 48);
        TrainingBlock.LighterWeekDue(evidence).ShouldBe(due);
        if (!due) return;

        var (proposal, limits) = Plan(evidence);
        limits.NoIncrease.ShouldBeTrue();
        proposal.ShouldNotBeNull().WeekKmAfter.ShouldBeLessThan(proposal.WeekKmBefore);
        proposal.Rationale.ShouldContain(r => r.StartsWith("You've built for three weeks", StringComparison.Ordinal));
        Accepted(evidence, proposal, limits);
        Plan(evidence with { PlannedCutback = true }).Proposal.ShouldBeNull();
    }

    [Fact]
    public void An_accepted_lighter_week_and_a_run_recorded_twice_are_recognised()
    {
        var evidence = Block([36, 42, 46, 48], 48, 48, 48);
        TrainingBlock.LighterWeekDue(evidence).ShouldBeTrue();
        var eased = Plan(evidence).Proposal!;
        var review = evidence.Reviews[1] with { Suggestion = CoachSuggestionStatus.Accepted, Proposal = eased with { ForWeek = Monday.AddDays(-7) } };
        review.TargetWeek.ShouldBe(Monday.AddDays(-7));
        (eased.WeekKmAfter < eased.WeekKmBefore * 0.93).ShouldBeTrue();
        TrainingBlock.LighterWeekDue(evidence with { Reviews = [evidence.Reviews[0], review] }).ShouldBeFalse();

        var twice = Block([30, 30, 30, 30], 48, 48, 48);
        TrainingBlock.Recent(twice with { Runs = [.. twice.Runs, .. twice.Runs.Select(r => r with { Samples = [] })] }).ShouldBe([30, 30, 30, 30]);
    }

    [Fact]
    public void A_jump_just_over_the_limit_never_rounds_to_no_change()
    {
        var evidence = Block([99.5, 99.5, 99.5, 99.5], 120);
        evidence = evidence with { Plan = evidence.Plan with { Sessions = [.. evidence.Plan.Sessions, Run(Monday.AddDays(3), SessionType.Easy, 71.95, PaceZone.Easy)] } };
        TrainingBlock.JumpFactor(evidence).ShouldBe(0.99);
        Plan(evidence).Proposal.ShouldNotBeNull();
    }

    [Fact]
    public void A_later_week_out_of_reach_is_said_once_and_changes_nothing()
    {
        TrainingBlock.Outlook(Block([44, 46, 44, 46], 52, 75, 90)).ShouldBe(
            "Further ahead, the plan asks for 75 km in the week of 25 Jan. Adding 10% a week from your 46 km gets you to about 61 km by then, so expect lighter suggestions unless your weeks catch up.");
        TrainingBlock.Outlook(Block([44, 46, 44, 46], 52, 56, 60)).ShouldBeNull();
    }
}
