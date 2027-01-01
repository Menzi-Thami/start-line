using Shouldly;
using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Coaching;

/// <summary>Leg days give way to demanding runs: moved when a clear day exists, otherwise lighter. Synthetic plans only.</summary>
public partial class WeeklyPlannerTests
{
    private static readonly DateTimeOffset Evening = new(2027, 1, 10, 20, 0, 0, TimeSpan.Zero);

    /// <summary>Hard legs on Monday, the day before intervals. Wednesday is the nearest day without gym and clear of both hard runs.</summary>
    private static (WeeklyEvidence Evidence, Week Week, PrivateSession Legs) HardMonday(params PrivateSession[] extra)
    {
        var week = FortyEight();
        var legs = Gym(Monday, GymClass.Lower) with { TargetRpe = 8, Sets = 8, Notes = "Squats and lunges." };
        var plan = week.Plan with { Sessions = [.. week.Plan.Sessions.Where(s => s.Date != Monday), legs, .. extra] };
        return (Evidence(week with { Plan = plan }), week, legs);
    }

    private static PrivatePrescription Accepted(WeeklyEvidence evidence, WeeklyProposal proposal, ProposalLimits limits) =>
        WeeklyProposalRules.Apply(evidence.Plan, proposal, Today, evidence.ProtectedDates, limits, evidence.Gym);

    private static GymFacts Moved(Guid id, DateOnly day) => new([new PrivateGymMove(id, day)], []);

    private static GymFacts Done(Guid id, DateOnly day, int? effort) => new([], [new PrivateGymCompletion(id, day, effort, Evening)]);

    [Fact]
    public void A_hard_leg_day_moves_clear_of_demanding_runs_and_the_running_stays_as_written()
    {
        var (evidence, _, legs) = HardMonday();
        var (proposal, limits) = Plan(evidence);

        var edit = proposal.ShouldNotBeNull().Edits.ShouldHaveSingleItem();
        edit.After.ShouldBe(legs with { Date = Monday.AddDays(2) });
        edit.Reason.ShouldBe("Leg day moves from Mon 11 Jan to Wed 13 Jan, clear of Intervals on Tue 12 Jan.");
        proposal.WeekKmAfter.ShouldBe(proposal.WeekKmBefore);
        proposal.Uncertainty.ShouldNotContain(u => u.StartsWith("Not enough evidence", StringComparison.Ordinal));
        limits.NoIncrease.ShouldBeTrue();
        var revised = Accepted(evidence, proposal, limits);
        revised.Sessions.Where(s => s.Type != SessionType.Strength).ShouldBe(evidence.Plan.Sessions.Where(s => s.Type != SessionType.Strength));

        // Once moved, the same plan has nothing left to settle.
        GymAdaptation.Suggest(evidence with { Plan = revised }, WeeklyAssessments.Assess(evidence)).ShouldBeEmpty();
    }

    [Fact]
    public void With_no_clear_day_the_leg_day_gets_fewer_sets_and_less_time_where_it_is()
    {
        var (evidence, _, legs) = HardMonday(Gym(Monday.AddDays(2), GymClass.Upper), Gym(Monday.AddDays(3), GymClass.Upper));
        var (proposal, limits) = Plan(evidence);

        var after = proposal.ShouldNotBeNull().Edits.ShouldHaveSingleItem().After;
        (after.Date, after.Sets, after.DurationMinutes, after.ReducedLoad, after.TargetRpe).ShouldBe((Monday, 5, 25, true, 5));
        after.Notes.ShouldNotBeNull().ShouldEndWith("Squats and lunges.");
        after.Id.ShouldBe(legs.Id);
        Accepted(evidence, proposal, limits).Sessions.ShouldContain(after);
    }

    [Fact]
    public void A_day_the_runner_chose_is_kept()
    {
        var (evidence, week, legs) = HardMonday();

        // They moved it clear themselves: nothing to do, and nothing held back.
        var clear = evidence with { Gym = Moved(legs.Id, Monday.AddDays(2)) };
        Plan(clear).Limits.NoIncrease.ShouldBeFalse();
        GymAdaptation.Suggest(clear, WeeklyAssessments.Assess(clear)).ShouldBeEmpty();

        // They moved it next to the long run: it gets lighter there, and isn't moved again.
        var saturday = week.Plan.Sessions.Single(s => s.Id == week.LegDay.Id);
        var near = evidence with
        {
            Plan = evidence.Plan with { Sessions = [.. evidence.Plan.Sessions.Where(s => s.Id != saturday.Id)] },
            Gym = Moved(legs.Id, Monday.AddDays(5)),
        };
        var (proposal, limits) = Plan(near);
        var edit = proposal.ShouldNotBeNull().Edits.ShouldHaveSingleItem();
        edit.After.Date.ShouldBe(legs.Date);
        edit.After.ReducedLoad.ShouldBeTrue();
        edit.MovedTo.ShouldBe(Monday.AddDays(5));   // shown on the day it's really on
        near.Gym.DayOf(Accepted(near, proposal, limits).Sessions.Single(s => s.Id == legs.Id)).ShouldBe(Monday.AddDays(5));
        var moved = proposal with { Edits = [edit with { After = legs with { Date = Monday.AddDays(2) } }] };
        Should.Throw<DomainException>(() => Accepted(near, moved, limits));
    }

    [Fact]
    public void A_run_the_runner_moved_counts_on_its_new_day()
    {
        var (evidence, week, _) = HardMonday();
        var moved = evidence with { Gym = GymFacts.None with { RunDays = new Dictionary<Guid, DateOnly> { [week.Quality.Id] = Monday.AddDays(3) } } };

        GymAdaptation.Suggest(moved, WeeklyAssessments.Assess(moved)).ShouldBeEmpty();
        PrivateWeekFocus.NearLegDay(moved, Monday.AddDays(3)).ShouldBeFalse();
    }

    [Theory]
    [InlineData(8, 8, true)]
    [InlineData(8, 5, false)]
    [InlineData(8, null, true)]
    [InlineData(5, 9, true)]
    [InlineData(5, null, false)]
    public void Finished_legs_count_as_they_felt_and_are_never_edited(int written, int? effort, bool eases)
    {
        var week = FortyEight();
        var legs = Gym(Today, GymClass.Lower) with { TargetRpe = written };
        var evidence = Evidence(week with { Plan = week.Plan with { Sessions = [.. week.Plan.Sessions, legs] } }) with { Gym = Done(legs.Id, Today, effort) };
        var (proposal, limits) = Plan(evidence);

        limits.NoIncrease.ShouldBe(eases);
        proposal.ShouldNotBeNull().Edits.ShouldNotContain(e => e.Before.Type == SessionType.Strength);
        proposal.Edits.Any(e => e.SessionId == week.Quality.Id && e.After.Type == SessionType.Easy).ShouldBe(eases);
    }

    [Fact]
    public void Strain_lightens_every_leg_day_and_leaves_upper_body_alone()
    {
        var week = FortyEight();
        var evidence = Evidence(week, feedback: [new PersonalFeedback(Today.AddDays(-1), 4, false, SessionType.LongRun) { Soreness = LegSoreness.Heavy }]);
        var (proposal, limits) = Plan(evidence);

        var gym = proposal.ShouldNotBeNull().Edits.Where(e => e.Before.Type == SessionType.Strength).ShouldHaveSingleItem();
        gym.SessionId.ShouldBe(week.LegDay.Id);
        (gym.After.Sets, gym.After.DurationMinutes, gym.After.ReducedLoad).ShouldBe((null, 25, true));
        Accepted(evidence, proposal, limits);
    }

    [Fact]
    public void Lighter_stops_at_a_floor_and_never_adds_anything()
    {
        var light = Gym(Monday, GymClass.Lower) with { Sets = 2, DurationMinutes = 15, ReducedLoad = true, TargetRpe = 3 };
        GymAdaptation.Lighter(light).ShouldBeNull();
        GymAdaptation.Lighter(light with { DurationMinutes = 10, Sets = 1 }).ShouldBeNull();
        GymAdaptation.Lighter(Gym(Monday, GymClass.Upper)).ShouldBeNull();
        var eased = GymAdaptation.Lighter(light with { Sets = 3, DurationMinutes = 25 }).ShouldNotBeNull();
        (eased.Sets, eased.DurationMinutes, eased.TargetRpe).ShouldBe((2, 15, 3));
        GymAdaptation.Lighter(light with { Sets = 20, DurationMinutes = 100, Notes = new string('a', 1000) }).ShouldNotBeNull().Notes!.Length.ShouldBe(1000);
    }

    [Theory]
    [InlineData("harder")]
    [InlineData("longer")]
    [InlineData("more sets")]
    [InlineData("full load")]
    [InlineData("renamed")]
    [InlineData("upper")]
    [InlineData("another week")]
    [InlineData("taken day")]
    [InlineData("before intervals")]
    [InlineData("protected day")]
    [InlineData("done")]
    [InlineData("today")]
    public void The_rules_refuse_any_other_gym_change(string what)
    {
        var (evidence, _, legs) = HardMonday();
        var (proposal, limits) = Plan(evidence);
        var today = Today;
        var upper = Gym(Monday.AddDays(3), GymClass.Upper);
        PrivateSession before = legs, after = legs with { Date = Monday.AddDays(2) };
        switch (what)
        {
            case "harder": after = legs with { TargetRpe = 9 }; break;
            case "longer": after = after with { DurationMinutes = 45 }; break;
            case "more sets": after = after with { Sets = 9 }; break;
            case "full load":
                before = legs with { ReducedLoad = true };
                after = legs with { TargetRpe = 5 };
                evidence = evidence with { Plan = evidence.Plan with { Sessions = [.. evidence.Plan.Sessions.Select(s => s.Id == legs.Id ? before : s)] } };
                break;
            case "renamed": after = after with { Title = "Something else" }; break;
            case "upper":
                (before, after) = (upper, upper with { DurationMinutes = 20 });
                evidence = evidence with { Plan = evidence.Plan with { Sessions = [.. evidence.Plan.Sessions, upper] } };
                break;
            case "another week": after = legs with { Date = Monday.AddDays(9) }; break;
            case "taken day": after = legs with { Date = Monday.AddDays(5) }; break;
            case "before intervals":
                before = legs with { Date = Monday.AddDays(2) };
                evidence = evidence with { Plan = evidence.Plan with { Sessions = [.. evidence.Plan.Sessions.Select(s => s.Id == legs.Id ? before : s)] } };
                after = legs;
                break;
            case "protected day": evidence = evidence with { ProtectedDates = new HashSet<DateOnly> { Monday.AddDays(2) } }; break;
            case "done": evidence = evidence with { Gym = Done(legs.Id, Monday, 4) }; break;
            case "today": today = Monday; break;
            default: throw new InvalidOperationException(what);
        }

        var changed = proposal! with { Edits = [new SessionEdit(before.Id, before, after, what)] };
        Should.Throw<DomainException>(() => WeeklyProposalRules.Apply(evidence.Plan, changed, today, evidence.ProtectedDates, limits, evidence.Gym));
    }

    [Fact]
    public void A_week_from_the_advisor_keeps_the_leg_day_the_rules_moved_and_a_hold_keeps_only_that()
    {
        var (evidence, _, legs) = HardMonday();
        var (rules, limits) = Plan(evidence);
        var easy = evidence.Plan.Sessions.First(s => s.Type == SessionType.Easy);
        var shorter = WeeklyOperations.WithDistance(easy, easy.DistanceKm - 1);
        var advised = rules! with { Source = ProposalSource.Provider, Edits = [new SessionEdit(easy.Id, easy, shorter, "Shorter.")], WeekKmAfter = rules.WeekKmBefore - 1 };

        var both = WeeklyPlanner.WithGymOf(advised, rules);
        both.Edits.Select(e => e.SessionId).ShouldBe([easy.Id, legs.Id]);
        Accepted(evidence, both, limits).Sessions.Single(s => s.Id == legs.Id).Date.ShouldBe(Monday.AddDays(2));

        var held = WeeklyPlanner.OnlyGym(both, evidence, WeeklyAssessments.Assess(evidence)).ShouldNotBeNull();
        held.Edits.ShouldHaveSingleItem().SessionId.ShouldBe(legs.Id);
        held.WeekKmAfter.ShouldBe(held.WeekKmBefore);
        WeeklyPlanner.OnlyGym(advised, evidence, WeeklyAssessments.Assess(evidence)).ShouldBeNull();
        WeeklyPlanner.WithGymOf(advised, null).ShouldBe(advised);
    }

    private static (SavedPlan Saved, PrivateSession Legs, WeeklyEvidence Evidence) AcceptedMove()
    {
        var (evidence, _, legs) = HardMonday();
        var (proposal, limits) = Plan(evidence);
        var saved = SavedPlan.CreatePrivate(Guid.NewGuid(), "Marathon", Inputs(), evidence.Plan);
        saved.ReviseByWeeklyPlan(Accepted(evidence, proposal!, limits), proposal!, Monday.AddDays(-7), Evening, "Next week", Today);
        return (saved, legs, evidence);
    }

    [Fact]
    public void An_accepted_leg_day_undoes_to_the_day_and_work_it_had()
    {
        var (saved, legs, _) = AcceptedMove();
        saved.Prescription!.Sessions.Single(s => s.Id == legs.Id).Date.ShouldBe(Monday.AddDays(2));
        saved.GymMoves.ShouldBeEmpty();

        saved.UndoWeeklyPlan(Monday.AddDays(-7), Today, new HashSet<DateOnly>(), Evening);
        saved.Prescription!.Sessions.Single(s => s.Id == legs.Id).ShouldBe(legs);
    }

    [Fact]
    public void Undo_never_overrides_a_later_move_a_finished_session_or_a_day_that_has_come()
    {
        void Refused(Action<SavedPlan, PrivateSession> then, DateOnly today)
        {
            var (saved, legs, _) = AcceptedMove();
            then(saved, legs);
            Should.Throw<DomainException>(() => saved.UndoWeeklyPlan(Monday.AddDays(-7), today, new HashSet<DateOnly>(), Evening));
            saved.Prescription!.Sessions.Single(s => s.Id == legs.Id).Date.ShouldBe(Monday.AddDays(2));
        }

        Refused((saved, legs) => saved.MoveGym(legs.Id, Monday.AddDays(3), Today), Today);
        Refused((_, _) => { }, Monday);   // Monday has come: it can't go back there
        Refused((saved, legs) => saved.CompleteGym(legs.Id, 6, true, Monday.AddDays(2), Evening), Monday.AddDays(2));
    }

    /// <summary>A strained week: lighter legs on Monday, an easier Wednesday and Sunday.</summary>
    private static (WeeklyEvidence Evidence, WeeklyProposal Proposal, ProposalLimits Limits, PrivateSession Legs) StrainedMonday()
    {
        var (evidence, week, legs) = HardMonday();
        // Tuesday's run stays out of it, so only Monday's gym has come by Monday.
        evidence = evidence with { Feedback = [new PersonalFeedback(Today.AddDays(-1), 4, false, SessionType.LongRun) { Soreness = LegSoreness.Heavy }] };
        var (proposal, limits) = Plan(evidence);
        proposal.ShouldNotBeNull().Edits.ShouldNotContain(e => e.SessionId == week.Quality.Id);
        return (evidence, proposal, limits, legs);
    }

    [Fact]
    public void A_gym_change_whose_day_has_come_never_holds_back_the_easier_runs()
    {
        var (evidence, proposal, limits, legs) = StrainedMonday();
        GymAdaptation.StillAhead(proposal, evidence.Gym, Today).ShouldBe(proposal);
        Should.Throw<DomainException>(() => WeeklyProposalRules.Apply(evidence.Plan, proposal, Monday, evidence.ProtectedDates, limits, evidence.Gym));

        var left = GymAdaptation.StillAhead(proposal, evidence.Gym, Monday);
        left.Edits.ShouldNotContain(e => e.SessionId == legs.Id);
        left.Edits.ShouldContain(e => e.Before.Type == SessionType.LongRun);
        left.WeekKmAfter.ShouldBe(proposal.WeekKmAfter);

        // Accepting then keeps what was applied, not what was offered.
        var kept = PersonalCoachWeek.Claim(Guid.NewGuid(), Monday.AddDays(-7), Evening);
        kept.Complete(Guid.NewGuid(), Good(Monday.AddDays(-7)) with { Proposal = proposal, Suggestion = CoachSuggestionStatus.Pending }, Evening);
        kept.Answer(true, Evening, left, "Runs only");
        kept.Review!.Proposal.ShouldBe(left);
        kept.Review.Change.Summary.ShouldBe("Runs only");
        WeeklyProposalRules.Apply(evidence.Plan, left, Monday, evidence.ProtectedDates, limits, evidence.Gym).Sessions.ShouldContain(legs);

        // With only gym in it, the day having come is the end of it.
        var only = WeeklyPlanner.OnlyGym(proposal with { Edits = [proposal.Edits.Single(e => e.SessionId == legs.Id)] }, evidence, WeeklyAssessments.Assess(evidence))!;
        Should.Throw<DomainException>(() => WeeklyProposalRules.Apply(evidence.Plan, GymAdaptation.StillAhead(only, evidence.Gym, Monday), Monday, evidence.ProtectedDates, limits, evidence.Gym));
    }

    [Fact]
    public void Undo_puts_the_runs_back_and_leaves_gym_that_has_come_or_was_done_as_it_is()
    {
        var (evidence, proposal, limits, legs) = StrainedMonday();
        var saved = SavedPlan.CreatePrivate(Guid.NewGuid(), "Marathon", Inputs(), evidence.Plan);
        saved.ReviseByWeeklyPlan(Accepted(evidence, proposal, limits), proposal, Monday.AddDays(-7), Evening, "Next week", Today);
        var change = saved.PrescriptionChanges.Single();
        saved.CanUndoWeeklyPlan(change, Monday).ShouldBeTrue();
        saved.CanUndoWeeklyPlan(change, Monday.AddDays(6)).ShouldBeFalse();

        saved.UndoWeeklyPlan(Monday.AddDays(-7), Monday, new HashSet<DateOnly>(), Evening);
        saved.Prescription!.Sessions.Single(s => s.Id == legs.Id).ReducedLoad.ShouldBeTrue();
        foreach (var run in evidence.Plan.Sessions.Where(s => s.Type != SessionType.Strength)) saved.Prescription.Sessions.ShouldContain(run);
        saved.CanUndoWeeklyPlan(saved.PrescriptionChanges.Single(), Monday).ShouldBeFalse();
    }

    [Fact]
    public void Undo_is_offered_only_while_it_would_work()
    {
        var (saved, legs, _) = AcceptedMove();
        saved.CanUndoWeeklyPlan(saved.PrescriptionChanges.Single(), Today).ShouldBeTrue();
        saved.CanUndoWeeklyPlan(saved.PrescriptionChanges.Single(), Monday).ShouldBeFalse();
        saved.MoveGym(legs.Id, Monday.AddDays(3), Today);
        saved.CanUndoWeeklyPlan(saved.PrescriptionChanges.Single(), Today).ShouldBeFalse();
    }

    [Fact]
    public void Accepting_is_refused_when_the_runner_moved_or_finished_that_gym_session_first()
    {
        var (evidence, _, legs) = HardMonday();
        var (proposal, limits) = Plan(evidence);
        var revised = Accepted(evidence, proposal!, limits);
        var saved = SavedPlan.CreatePrivate(Guid.NewGuid(), "Marathon", Inputs(), evidence.Plan);
        saved.MoveGym(legs.Id, Monday.AddDays(3), Today);

        Should.Throw<DomainException>(() => saved.ReviseByWeeklyPlan(revised, proposal!, Monday.AddDays(-7), Evening, "Next week", Today));
        Should.Throw<DomainException>(() => WeeklyProposalRules.Apply(evidence.Plan, proposal!, Today, evidence.ProtectedDates, limits, GymFacts.Of(saved)));
        saved.GymMoves.Single().Date.ShouldBe(Monday.AddDays(3));
        saved.Prescription.ShouldBe(evidence.Plan);
    }

    [Fact]
    public void A_leg_day_the_watch_saw_run_long_is_said_once()
    {
        var week = FortyEight();
        var legs = Gym(Monday.AddDays(-6), GymClass.Lower) with { DurationMinutes = 15, ReducedLoad = true, TargetRpe = 3 };
        var evidence = Evidence(week) with { PastSessions = [legs, Gym(Monday.AddDays(-7), GymClass.Upper)] };

        GymAdaptation.Overruns(evidence, [new PersonalGymSession(legs.Date, 60)]).ShouldHaveSingleItem().ShouldContain("took 60 min and the plan asked for 15 min");
        GymAdaptation.Overruns(evidence, [new PersonalGymSession(legs.Date, 25), new PersonalGymSession(Monday.AddDays(-7), 90)]).ShouldBeEmpty();
    }
}
