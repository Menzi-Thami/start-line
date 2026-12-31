using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Plans;

public sealed class LifeHappensTests
{
    // Monday 2 November: Mon easy, Tue intervals, Wed rest, Thu easy, Fri rest, Sat rest, Sun long run.
    private static readonly DateOnly Monday = new(2026, 11, 2);

    private static PlannedSession Run(int day, SessionType type, double km) => new(Monday.AddDays(day), type, type.ToString(), "", "", km, PaceZone.Easy);

    private static TrainingPlan Plan() => new(Distance.FromKilometres(21.0975), DistanceCategory.HalfMarathon, new DateOnly(2026, 12, 20), TimeSpan.FromHours(1.9),
        Monday,
        new Dictionary<PaceZone, PaceRange> { [PaceZone.Easy] = new(Pace.FromSecondsPerKilometre(330), Pace.FromSecondsPerKilometre(360)) },
        [new PlanWeek(1, Monday, TrainingPhase.Base, false, [Run(0, SessionType.Easy, 6), Run(1, SessionType.Intervals, 9), Run(3, SessionType.Easy, 7), Run(6, SessionType.LongRun, 16)])],
        []);

    // Before the plan starts (Saturday 31 October; week 1 starts Monday 2 November), the runner can move a run in the week
    // they're about to start, to a free day in that week, never onto the days before the plan.
    [Fact]
    public void Before_the_plan_starts_a_run_in_its_first_week_moves_within_that_week()
    {
        var saturdayBefore = Monday.AddDays(-2);
        var offered = LifeHappens.Propose(Plan(), saturdayBefore, new(LifeSituation.MoveRun, Date: Monday.AddDays(1)), []);
        offered.MoveTargets.ShouldBe([Monday.AddDays(2), Monday.AddDays(4), Monday.AddDays(5)]);

        var moved = LifeHappens.Propose(Plan(), saturdayBefore, new(LifeSituation.MoveRun, Date: Monday.AddDays(1), MoveTo: Monday.AddDays(2)), []);
        var sessions = RemainingWeek.Apply(Plan(), moved.Changes).Weeks[0].Sessions;
        sessions.ShouldContain(s => s.Date == Monday.AddDays(2) && s.Type == SessionType.Intervals);
        sessions.ShouldNotContain(s => s.Date == Monday.AddDays(1));

        // The days before the plan aren't offered, and a run two weeks out still can't move.
        Should.Throw<DomainException>(() => LifeHappens.Propose(Plan(), saturdayBefore, new(LifeSituation.MoveRun, Date: Monday.AddDays(1), MoveTo: saturdayBefore.AddDays(1)), []));
        LifeHappens.Propose(Plan(), saturdayBefore, new(LifeSituation.MoveLongRun), []).MoveTargets.ShouldAllBe(d => d >= Monday && d < Monday.AddDays(7));
        LifeHappens.Propose(Plan(), saturdayBefore, new(LifeSituation.SwapRuns, Date: Monday.AddDays(1)), []).MoveTargets.ShouldContain(Monday.AddDays(3));
    }

    [Fact]
    public void Any_run_this_week_moves_to_any_free_day_this_week_even_next_to_a_hard_one()
    {
        var today = Monday;
        // Tuesday's intervals: Wed, Fri and Sat are free, and Wed is next to nothing hard once Tuesday moves.
        var offered = LifeHappens.Propose(Plan(), today, new(LifeSituation.MoveRun, Date: Monday.AddDays(1)), []);
        offered.MoveTargets.ShouldBe([Monday.AddDays(2), Monday.AddDays(4), Monday.AddDays(5)]);

        // Saturday sits beside Sunday's long run: allowed here (the app warns), unlike Move my long run.
        var moved = LifeHappens.Propose(Plan(), today, new(LifeSituation.MoveRun, Date: Monday.AddDays(1), MoveTo: Monday.AddDays(5)), []);
        var sessions = RemainingWeek.Apply(Plan(), moved.Changes).Weeks[0].Sessions;
        sessions.ShouldContain(s => s.Date == Monday.AddDays(5) && s.Type == SessionType.Intervals && s.DistanceKm == 9);
        sessions.ShouldNotContain(s => s.Date == Monday.AddDays(1));

        Should.Throw<DomainException>(() => LifeHappens.Propose(Plan(), today, new(LifeSituation.MoveRun, Date: Monday.AddDays(1), MoveTo: Monday.AddDays(3)), []));
        Should.Throw<DomainException>(() => LifeHappens.Propose(Plan(), today, new(LifeSituation.MoveRun, Date: Monday.AddDays(2)), []));
        Should.Throw<DomainException>(() => LifeHappens.Propose(Plan(), Monday.AddDays(3), new(LifeSituation.MoveRun, Date: Monday.AddDays(1)), []));
    }

    [Fact]
    public void A_shakeout_moves_from_thursday_to_friday_before_saturday_race()
    {
        var raceDay = Monday.AddDays(5);
        var plan = new TrainingPlan(Distance.FromKilometres(21.0975), DistanceCategory.HalfMarathon,
            raceDay, TimeSpan.FromMinutes(110), Monday,
            new Dictionary<PaceZone, PaceRange>
            {
                [PaceZone.Easy] = new(Pace.FromSecondsPerKilometre(330), Pace.FromSecondsPerKilometre(360))
            },
            [new PlanWeek(1, Monday, TrainingPhase.Taper, false,
                [Run(3, SessionType.Shakeout, 4.5), Run(5, SessionType.Race, 21.0975)])], []);

        var thursday = Monday.AddDays(3);
        var friday = Monday.AddDays(4);
        var choice = LifeHappens.Propose(plan, thursday, new(LifeSituation.MoveRun, Date: thursday), []);
        choice.MoveTargets.ShouldContain(friday);

        var moved = LifeHappens.Propose(plan, thursday, new(LifeSituation.MoveRun, Date: thursday, MoveTo: friday), []);
        var days = RemainingWeek.Apply(plan, moved.Changes).Weeks[0].Sessions;
        days.ShouldContain(s => s.Date == friday && s.Type == SessionType.Shakeout && s.DistanceKm == 4.5);
        days.ShouldNotContain(s => s.Date == thursday && s.Type == SessionType.Shakeout);
        days.ShouldContain(s => s.Date == raceDay && s.Type == SessionType.Race);
    }

    [Fact]
    public void An_explicit_move_can_put_a_hard_workout_on_race_eve_but_never_race_day()
    {
        var raceDay = Monday.AddDays(5);
        var plan = new TrainingPlan(Distance.FromKilometres(21.0975), DistanceCategory.HalfMarathon,
            raceDay, TimeSpan.FromMinutes(110), Monday,
            new Dictionary<PaceZone, PaceRange>
            {
                [PaceZone.Easy] = new(Pace.FromSecondsPerKilometre(330), Pace.FromSecondsPerKilometre(360))
            },
            [new PlanWeek(1, Monday, TrainingPhase.Taper, false,
                [Run(3, SessionType.Intervals, 4.5), Run(5, SessionType.Race, 21.0975)])], []);
        var thursday = Monday.AddDays(3);
        var friday = Monday.AddDays(4);
        var choice = LifeHappens.Propose(plan, thursday, new(LifeSituation.MoveRun, Date: thursday), []);
        choice.MoveTargets.ShouldContain(friday);
        LifeHappens.Propose(plan, thursday, new(LifeSituation.MoveRun, Date: thursday, MoveTo: friday), []).Changes.ShouldNotBeEmpty();
        Should.Throw<DomainException>(() => LifeHappens.Propose(plan, thursday,
            new(LifeSituation.MoveRun, Date: thursday, MoveTo: raceDay), []));
    }

    [Fact]
    public void A_long_run_moves_only_to_a_free_day_with_no_hard_run_either_side_and_rests_its_old_day()
    {
        var today = Monday;
        var offered = LifeHappens.Propose(Plan(), today, new(LifeSituation.MoveLongRun), []);
        // Wed sits next to Tuesday's intervals; Fri and Sat are free and clear.
        offered.MoveTargets.ShouldBe([Monday.AddDays(4), Monday.AddDays(5)]);
        offered.Changes.ShouldBeEmpty();

        var moved = LifeHappens.Propose(Plan(), today, new(LifeSituation.MoveLongRun, MoveTo: Monday.AddDays(5)), []);
        moved.Changes.Count.ShouldBe(2);
        moved.Changes[0].ShouldSatisfyAllConditions(c => c.Date.ShouldBe(Monday.AddDays(6)), c => c.EasyKm.ShouldBeNull());
        moved.Changes[1].ShouldSatisfyAllConditions(c => c.Date.ShouldBe(Monday.AddDays(5)), c => c.MovedFrom.ShouldBe(Monday.AddDays(6)));

        var applied = RemainingWeek.Apply(Plan(), moved.Changes);
        var sessions = applied.Weeks[0].Sessions;
        sessions.ShouldContain(s => s.Date == Monday.AddDays(5) && s.Type == SessionType.LongRun && s.DistanceKm == 16);
        sessions.ShouldNotContain(s => s.Date == Monday.AddDays(6));
        Should.Throw<DomainException>(() => LifeHappens.Propose(Plan(), today, new(LifeSituation.MoveLongRun, MoveTo: Monday.AddDays(2)), []));
    }

    [Fact]
    public void A_missed_key_session_can_be_made_up_on_a_safe_day_but_a_missed_easy_run_is_let_go()
    {
        var today = Monday.AddDays(3);
        var intervals = LifeHappens.Propose(Plan(), today, new(LifeSituation.MissedRun, Date: Monday.AddDays(1)), []);
        // Friday is clear; Saturday is the day before Sunday's long run, so not offered.
        intervals.MoveTargets.ShouldBe([Monday.AddDays(4)]);
        var made = LifeHappens.Propose(Plan(), today, new(LifeSituation.MissedRun, Date: Monday.AddDays(1), MoveTo: Monday.AddDays(4)), []);
        made.Changes.ShouldHaveSingleItem().MovedFrom.ShouldBe(Monday.AddDays(1));
        // The missed day stays in history as it was.
        RemainingWeek.Apply(Plan(), made.Changes).Weeks[0].Sessions.ShouldContain(s => s.Date == Monday.AddDays(1) && s.Type == SessionType.Intervals);

        LifeHappens.Propose(Plan(), today, new(LifeSituation.MissedRun, Date: Monday), []).MoveTargets.ShouldBeEmpty();
    }

    [Fact]
    public void Short_on_time_turns_a_hard_session_into_an_easy_run_that_fits()
    {
        var change = LifeHappens.Propose(Plan(), Monday, new(LifeSituation.ShortOnTime, Date: Monday.AddDays(1), Minutes: 30), []).Changes.ShouldHaveSingleItem();
        // 30 minutes at 6:00/km is 5 km of easy running.
        change.EasyKm.ShouldBe(5);
        change.OriginalType.ShouldBe(SessionType.Intervals);
        // An easy run that already fits stays as it is.
        LifeHappens.Propose(Plan(), Monday, new(LifeSituation.ShortOnTime, Date: Monday, Minutes: 60), []).Changes.ShouldBeEmpty();
    }

    [Fact]
    public void Unwell_rests_the_days_given_then_eases_the_next_two_runs()
    {
        var changes = LifeHappens.Propose(Plan(), Monday, new(LifeSituation.Unwell, Days: 2), []).Changes;
        changes.Where(c => c.EasyKm is null).Select(c => c.Date).ShouldBe([Monday, Monday.AddDays(1)]);
        // Thursday's 7 km easy and Sunday's long run come back capped at 5 km.
        changes.Where(c => c.EasyKm is not null).Select(c => (c.Date, c.EasyKm)).ShouldBe([(Monday.AddDays(3), 5.0), (Monday.AddDays(6), 5.0)]);
    }

    [Fact]
    public void Travelling_without_running_rests_those_days_and_a_restore_undoes_a_move_whole()
    {
        var resting = LifeHappens.Propose(Plan(), Monday, new(LifeSituation.Travelling, Date: Monday, Until: Monday.AddDays(1), CanRun: false), []).Changes;
        resting.Select(c => c.Date).ShouldBe([Monday, Monday.AddDays(1)]);
        resting.ShouldAllBe(c => c.EasyKm == null);

        var saved = SavedPlan.Create(Guid.NewGuid(), "Club half", new SavedPlanInputs(null, "Club half", 21.1, new DateOnly(2026, 12, 20), TimeSpan.FromMinutes(110),
            [DayOfWeek.Tuesday, DayOfWeek.Sunday], DayOfWeek.Sunday, 30, Experience.Regular, [], Monday));
        var move = LifeHappens.Propose(Plan(), Monday, new(LifeSituation.MoveLongRun, MoveTo: Monday.AddDays(4)), []).Changes;
        saved.ApplyLifeChange(move, Monday);
        saved.Adjustments.Count.ShouldBe(2);
        saved.RestoreOriginal([Monday.AddDays(4)], Monday);
        saved.Adjustments.ShouldBeEmpty();
        Should.Throw<DomainException>(() => saved.ApplyLifeChange([move[0] with { Date = Monday.AddDays(-1) }], Monday));
    }

    private static SavedPlan Saved() => SavedPlan.Create(Guid.NewGuid(), "Club half", new SavedPlanInputs(null, "Club half", 21.1, new DateOnly(2026, 12, 20),
        TimeSpan.FromMinutes(110), [DayOfWeek.Tuesday, DayOfWeek.Sunday], DayOfWeek.Sunday, 30, Experience.Regular, [], Monday));

    private static IReadOnlyList<PlannedSession> Shown(IReadOnlyList<SessionRevision> adjustments) => RemainingWeek.Apply(Plan(), adjustments).Weeks[0].Sessions;

    [Fact]
    public void Two_runs_swap_days_as_written_and_a_restore_from_either_day_puts_both_back()
    {
        var tuesday = Monday.AddDays(1);
        var thursday = Monday.AddDays(3);
        // Tuesday's intervals can trade with any run left this week: Monday (today), Thursday or Sunday.
        LifeHappens.Propose(Plan(), Monday, new(LifeSituation.SwapRuns, Date: tuesday), []).MoveTargets.ShouldBe([Monday, thursday, Monday.AddDays(6)]);

        var swap = LifeHappens.Propose(Plan(), Monday, new(LifeSituation.SwapRuns, Date: tuesday, MoveTo: thursday), []).Changes;
        var saved = Saved();
        saved.ApplyLifeChange(swap, Monday);
        var days = Shown(saved.Adjustments);
        days.Where(s => s.Date == tuesday).ShouldHaveSingleItem().ShouldSatisfyAllConditions(s => s.Type.ShouldBe(SessionType.Easy), s => s.DistanceKm.ShouldBe(7));
        days.Where(s => s.Date == thursday).ShouldHaveSingleItem().ShouldSatisfyAllConditions(s => s.Type.ShouldBe(SessionType.Intervals), s => s.DistanceKm.ShouldBe(9));
        days.Count.ShouldBe(4);

        saved.RestoreOriginal([thursday], Monday);
        saved.Adjustments.ShouldBeEmpty();
    }

    [Fact]
    public void A_swap_can_reach_race_eve_but_never_race_day_and_only_offers_runs()
    {
        // Saturday race: Thursday's intervals can trade with Friday's shakeout (it would sit on race eve).
        var raceDay = Monday.AddDays(5);
        var plan = new TrainingPlan(Distance.FromKilometres(21.0975), DistanceCategory.HalfMarathon, raceDay, TimeSpan.FromMinutes(110), Monday,
            new Dictionary<PaceZone, PaceRange> { [PaceZone.Easy] = new(Pace.FromSecondsPerKilometre(330), Pace.FromSecondsPerKilometre(360)) },
            [new PlanWeek(1, Monday, TrainingPhase.Taper, false,
                [Run(1, SessionType.Easy, 5), Run(3, SessionType.Intervals, 4.5), Run(4, SessionType.Shakeout, 3), Run(5, SessionType.Race, 21.0975)])], []);
        var thursday = Monday.AddDays(3);
        LifeHappens.Propose(plan, Monday, new(LifeSituation.SwapRuns, Date: thursday), []).MoveTargets.ShouldBe([Monday.AddDays(1), Monday.AddDays(4)]);
        LifeHappens.Propose(plan, Monday, new(LifeSituation.SwapRuns, Date: thursday, MoveTo: Monday.AddDays(4)), []).Changes.ShouldNotBeEmpty();
        Should.Throw<DomainException>(() => LifeHappens.Propose(plan, Monday, new(LifeSituation.SwapRuns, Date: thursday, MoveTo: raceDay), []));
        // A free day isn't a swap: that's Move run.
        Should.Throw<DomainException>(() => LifeHappens.Propose(Plan(), Monday, new(LifeSituation.SwapRuns, Date: Monday.AddDays(1), MoveTo: Monday.AddDays(2)), []));
    }

    [Fact]
    public void A_moved_run_moves_again_and_moving_it_back_home_cancels_the_move()
    {
        var (tuesday, wednesday, friday) = (Monday.AddDays(1), Monday.AddDays(2), Monday.AddDays(4));
        var saved = SavedPlan.MergeAdjustments([], LifeHappens.Propose(Plan(), Monday, new(LifeSituation.MoveRun, Date: tuesday, MoveTo: wednesday), []).Changes);

        // Reschedule again: Wednesday's intervals (written for Tuesday) go to Friday. Only one copy, and Tuesday still rests.
        var again = LifeHappens.Propose(RemainingWeek.Apply(Plan(), saved), Monday, new(LifeSituation.MoveRun, Date: wednesday, MoveTo: friday), [], saved);
        var moved = SavedPlan.MergeAdjustments(saved, again.Changes);
        var days = Shown(moved);
        days.Where(s => s.Type == SessionType.Intervals).ShouldHaveSingleItem().Date.ShouldBe(friday);
        days.ShouldNotContain(s => s.Date == tuesday || s.Date == wednesday);

        // Back to the day it was written for: the plan is as first built.
        var home = LifeHappens.Propose(RemainingWeek.Apply(Plan(), moved), Monday, new(LifeSituation.MoveRun, Date: friday, MoveTo: tuesday), [], moved);
        SavedPlan.MergeAdjustments(moved, home.Changes).ShouldBeEmpty();
    }

    [Fact]
    public void Swapping_two_runs_back_leaves_the_plan_as_first_built()
    {
        var (tuesday, thursday) = (Monday.AddDays(1), Monday.AddDays(3));
        var swapped = SavedPlan.MergeAdjustments([], LifeHappens.Propose(Plan(), Monday, new(LifeSituation.SwapRuns, Date: tuesday, MoveTo: thursday), []).Changes);
        var back = LifeHappens.Propose(RemainingWeek.Apply(Plan(), swapped), Monday, new(LifeSituation.SwapRuns, Date: tuesday, MoveTo: thursday), [], swapped);
        SavedPlan.MergeAdjustments(swapped, back.Changes).ShouldBeEmpty();
    }

    /// <summary>The runner makes this change: previewed as the app does, applied, and the two must agree.</summary>
    private static IReadOnlyList<PlannedSession> Make(SavedPlan saved, LifeChange change, DateOnly? today = null)
    {
        var changes = LifeHappens.Propose(RemainingWeek.Apply(Plan(), saved.Adjustments), today ?? Monday, change, [], saved.Adjustments).Changes;
        var preview = Shown(SavedPlan.MergeAdjustments(saved.Adjustments, changes));
        saved.ApplyLifeChange(changes, today ?? Monday);
        Shown(saved.Adjustments).ShouldBe(preview);
        return preview;
    }

    private static IReadOnlyList<PlannedSession> Ask(SavedPlan saved, SessionAdjustmentRequest request)
    {
        var proposal = SessionAdjuster.Propose(RemainingWeek.Apply(Plan(), saved.Adjustments), Monday, request, [], Plan());
        saved.ApplySessionAdjustment(proposal.Change.ShouldNotBeNull(proposal.Reason), Monday);
        var days = Shown(saved.Adjustments);
        days.SingleOrDefault(s => s.Date == request.Date).ShouldBe(proposal.After);
        return days;
    }

    private static (DateOnly, SessionType, double)[] Days(IEnumerable<PlannedSession> sessions) => [.. sessions.Select(s => (s.Date, s.Type, s.DistanceKm))];

    private static readonly (DateOnly, SessionType, double)[] AsWritten = Days(Plan().Weeks[0].Sessions);

    public static TheoryData<string, double?> WaysToChangeADay => new()
    {
        { "short on time", 5 },
        { "unwell", null },
        { "back from being unwell", 5 },
        { "travelling, still running", 8 },
        { "travelling, not running", null },
        { "easing the rest of the week", 8 },
        { "an exact distance", 4 },
    };

    // Tuesday's intervals move to Wednesday, then Wednesday changes: the run that's there now changes, and only that one.
    [Theory]
    [MemberData(nameof(WaysToChangeADay))]
    public void A_moved_run_changes_on_its_new_day_and_a_restore_puts_it_back_where_it_was_written(string way, double? km)
    {
        var (tuesday, wednesday) = (Monday.AddDays(1), Monday.AddDays(2));
        var saved = Saved();
        Make(saved, new(LifeSituation.MoveRun, Date: tuesday, MoveTo: wednesday));

        var days = way switch
        {
            "short on time" => Make(saved, new(LifeSituation.ShortOnTime, Date: wednesday, Minutes: 30)),
            "unwell" => Make(saved, new(LifeSituation.Unwell, Days: 3)),
            "back from being unwell" => Make(saved, new(LifeSituation.Unwell, Days: 1)),
            "travelling, still running" => Make(saved, new(LifeSituation.Travelling, Date: wednesday, Until: wednesday)),
            "travelling, not running" => Make(saved, new(LifeSituation.Travelling, Date: wednesday, Until: wednesday, CanRun: false)),
            "an exact distance" => Ask(saved, new(wednesday, AdjustmentKind.Distance, Km: 4)),
            _ => Ease(saved),
        };

        days.Where(s => s.Date == wednesday).Select(s => (s.Type, s.DistanceKm)).ShouldBe(km is { } left ? [(SessionType.Easy, left)] : []);
        days.ShouldNotContain(s => s.Date == tuesday || s.Type == SessionType.Intervals);

        saved.RestoreOriginal([.. saved.Adjustments.Select(r => r.Date)], Monday);
        Days(Shown(saved.Adjustments)).ShouldBe(AsWritten);
    }

    // Monday's run was skipped, so the rest of the week eases.
    private static IReadOnlyList<PlannedSession> Ease(SavedPlan saved)
    {
        var skipped = SessionCheckIn.Create(Guid.NewGuid(), Monday, SessionType.Easy, new CheckInAnswers(CheckInStatus.Skipped, null));
        saved.AdjustRemainingWeek(RemainingWeek.Preview(RemainingWeek.Apply(Plan(), saved.Adjustments), [skipped], [], Monday), Monday);
        return Shown(saved.Adjustments);
    }

    [Fact]
    public void A_shortened_run_stays_shortened_wherever_it_moves_next()
    {
        var (tuesday, wednesday, friday) = (Monday.AddDays(1), Monday.AddDays(2), Monday.AddDays(4));
        var saved = Saved();
        Make(saved, new(LifeSituation.MoveRun, Date: tuesday, MoveTo: wednesday));
        Make(saved, new(LifeSituation.ShortOnTime, Date: wednesday, Minutes: 30));

        (DateOnly, SessionType, double)[] rest = [.. AsWritten.Where(d => d.Item1 != tuesday)];
        Days(Make(saved, new(LifeSituation.MoveRun, Date: wednesday, MoveTo: friday))).ShouldBe([rest[0], rest[1], (friday, SessionType.Easy, 5), rest[2]]);
        // Home again it's no longer moved, but it's still the shorter run the runner asked for. From there it can leave again.
        Days(Make(saved, new(LifeSituation.MoveRun, Date: friday, MoveTo: tuesday))).ShouldBe([rest[0], (tuesday, SessionType.Easy, 5), rest[1], rest[2]]);
        saved.Adjustments.ShouldHaveSingleItem().ShouldSatisfyAllConditions(r => r.MovedFrom.ShouldBeNull(), r => r.OriginalType.ShouldBe(SessionType.Intervals), r => r.OriginalKm.ShouldBe(9));
        Days(Make(saved, new(LifeSituation.MoveRun, Date: tuesday, MoveTo: wednesday))).ShouldBe([rest[0], (wednesday, SessionType.Easy, 5), rest[1], rest[2]]);

        saved.RestoreOriginal([wednesday], Monday);
        saved.Adjustments.ShouldBeEmpty();
    }

    [Fact]
    public void Swapped_runs_change_one_at_a_time_and_swap_back_with_their_changes()
    {
        var (tuesday, thursday) = (Monday.AddDays(1), Monday.AddDays(3));
        var saved = Saved();
        Make(saved, new(LifeSituation.SwapRuns, Date: tuesday, MoveTo: thursday));

        // Thursday has two changes of its own by now: its easy run left, and the intervals arrived. Only the arrival shortens.
        Days(Make(saved, new(LifeSituation.ShortOnTime, Date: thursday, Minutes: 30)))
            .ShouldBe([AsWritten[0], (tuesday, SessionType.Easy, 7), (thursday, SessionType.Easy, 5), AsWritten[3]]);
        Days(Ask(saved, new(tuesday, AdjustmentKind.Distance, Km: 6)))
            .ShouldBe([AsWritten[0], (tuesday, SessionType.Easy, 6), (thursday, SessionType.Easy, 5), AsWritten[3]]);

        var back = Make(saved, new(LifeSituation.SwapRuns, Date: tuesday, MoveTo: thursday));
        Days(back).ShouldBe([AsWritten[0], (tuesday, SessionType.Easy, 5), (thursday, SessionType.Easy, 6), AsWritten[3]]);
        saved.RestoreOriginal([tuesday, thursday], Monday);
        saved.Adjustments.ShouldBeEmpty();
    }

    [Fact]
    public void A_rest_left_by_a_run_that_moved_away_never_rests_the_run_that_arrives()
    {
        var (tuesday, wednesday, thursday) = (Monday.AddDays(1), Monday.AddDays(2), Monday.AddDays(3));
        var saved = Saved();
        Make(saved, new(LifeSituation.MoveRun, Date: tuesday, MoveTo: wednesday));
        Days(Make(saved, new(LifeSituation.MoveRun, Date: thursday, MoveTo: tuesday)))
            .ShouldBe([AsWritten[0], (tuesday, SessionType.Easy, 7), (wednesday, SessionType.Intervals, 9), AsWritten[3]]);
        Days(Make(saved, new(LifeSituation.ShortOnTime, Date: tuesday, Minutes: 20)))
            .ShouldBe([AsWritten[0], (tuesday, SessionType.Easy, 3.25), (wednesday, SessionType.Intervals, 9), AsWritten[3]]);

        // The easy run is on the day the intervals go back to, so it goes home as well: no run is lost or stacked.
        saved.RestoreOriginal([wednesday], Monday);
        saved.Adjustments.ShouldBeEmpty();
    }

    [Fact]
    public void A_day_a_moved_run_rests_on_is_free_for_another_and_a_restore_puts_both_back()
    {
        var (tuesday, wednesday, thursday) = (Monday.AddDays(1), Monday.AddDays(2), Monday.AddDays(3));
        var saved = Saved();
        Make(saved, new(LifeSituation.MoveRun, Date: tuesday, MoveTo: wednesday));
        Make(saved, new(LifeSituation.Travelling, Date: wednesday, Until: wednesday, CanRun: false));
        Days(Make(saved, new(LifeSituation.MoveRun, Date: thursday, MoveTo: wednesday)))
            .ShouldBe([AsWritten[0], (wednesday, SessionType.Easy, 7), AsWritten[3]]);
        // The change is for the run that's there, not the one resting.
        Days(Make(saved, new(LifeSituation.ShortOnTime, Date: wednesday, Minutes: 30)))
            .ShouldBe([AsWritten[0], (wednesday, SessionType.Easy, 5), AsWritten[3]]);

        saved.RestoreOriginal([tuesday], Monday);
        saved.Adjustments.ShouldBeEmpty();
    }

    [Fact]
    public void A_missed_session_made_up_later_can_be_shortened_and_its_missed_day_stays_as_history()
    {
        var (tuesday, thursday, friday) = (Monday.AddDays(1), Monday.AddDays(3), Monday.AddDays(4));
        var saved = Saved();
        Make(saved, new(LifeSituation.MissedRun, Date: tuesday, MoveTo: friday), thursday);
        Days(Make(saved, new(LifeSituation.ShortOnTime, Date: friday, Minutes: 30), thursday))
            .ShouldBe([AsWritten[0], AsWritten[1], AsWritten[2], (friday, SessionType.Easy, 5), AsWritten[3]]);

        // Rested instead, it can be made up again, as written.
        Make(saved, new(LifeSituation.Travelling, Date: friday, Until: friday, CanRun: false), thursday).ShouldNotContain(s => s.Date == friday);
        Days(Make(saved, new(LifeSituation.MissedRun, Date: tuesday, MoveTo: friday), thursday)).ShouldContain((friday, SessionType.Intervals, 9));
        saved.RestoreOriginal([friday], thursday);
        saved.Adjustments.ShouldBeEmpty();
    }

    [Fact]
    public void A_moved_run_only_grows_from_what_the_plan_wrote()
    {
        var (wednesday, thursday) = (Monday.AddDays(2), Monday.AddDays(3));
        var saved = Saved();
        Make(saved, new(LifeSituation.MoveRun, Date: thursday, MoveTo: wednesday));
        // 7 km can grow by a fifth, to 8.25. Asking again doesn't start from there.
        Days(Ask(saved, new(wednesday, AdjustmentKind.Distance, Km: 8.25))).ShouldContain((wednesday, SessionType.Easy, 8.25));
        SessionAdjuster.Propose(RemainingWeek.Apply(Plan(), saved.Adjustments), Monday, new(wednesday, AdjustmentKind.Distance, Km: 9), [], Plan())
            .Outcome.ShouldBe(AdjustmentOutcome.NotRecommended);
    }

    [Fact]
    public void A_run_moved_then_shortened_then_done_on_another_day_is_there_once()
    {
        var (tuesday, wednesday, friday) = (Monday.AddDays(1), Monday.AddDays(2), Monday.AddDays(4));
        var saved = Saved();
        Make(saved, new(LifeSituation.MoveRun, Date: tuesday, MoveTo: wednesday));
        Make(saved, new(LifeSituation.ShortOnTime, Date: wednesday, Minutes: 30));
        var plan = RemainingWeek.Apply(Plan(), saved.Adjustments);

        var done = RunOnAnotherDay.Of(plan, friday, wednesday, SessionType.Easy, friday, saved.Adjustments);
        done.Written.ShouldBe(tuesday);
        Days(RunOnAnotherDay.Lay(plan, [done]).Weeks[0].Sessions).ShouldBe([AsWritten[0], AsWritten[2], (friday, SessionType.Easy, 5), AsWritten[3]]);
    }

    // The run left Tuesday, which has gone by, or was due on Wednesday, which has. Restoring the day ahead undoes the move whole.
    [Theory]
    [InlineData(1, 4, 4)]
    [InlineData(6, 2, 6)]
    public void A_restore_undoes_a_move_whole_when_one_of_its_days_has_gone_by(int written, int movedTo, int restored)
    {
        var thursday = Monday.AddDays(3);
        var saved = Saved();
        Make(saved, new(LifeSituation.ShortOnTime, Date: Monday, Minutes: 30));
        Make(saved, new(LifeSituation.MoveRun, Date: Monday.AddDays(written), MoveTo: Monday.AddDays(movedTo)));

        saved.RestoreOriginal([Monday.AddDays(restored)], thursday);
        // Monday went by shorter, and stays that way.
        Days(Shown(saved.Adjustments)).ShouldBe([(Monday, SessionType.Easy, 5), .. AsWritten.Skip(1)]);
    }

    [Fact]
    public void A_move_that_is_over_stays_as_it_was()
    {
        var saved = Saved();
        Make(saved, new(LifeSituation.MoveRun, Date: Monday.AddDays(1), MoveTo: Monday.AddDays(2)));
        var before = saved.Adjustments;
        saved.RestoreOriginal([Monday.AddDays(1), Monday.AddDays(2), Monday.AddDays(6)], Monday.AddDays(3));
        saved.Adjustments.ShouldBe(before);
    }
}
