using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Plans;

/// <summary>What was run is laid over the plan last, so nothing that happens to the plan can lose it, double it or move another run.</summary>
public sealed class RunOnAnotherDayTests
{
    // Monday 2 November: Mon easy, Tue intervals, Wed rest, Thu easy, Fri rest, Sat rest, Sun long run.
    private static readonly DateOnly Monday = new(2026, 11, 2);
    private static readonly DateOnly Tuesday = Monday.AddDays(1), Wednesday = Monday.AddDays(2), Thursday = Monday.AddDays(3), Friday = Monday.AddDays(4), Sunday = Monday.AddDays(6);

    private static PlannedSession Run(DateOnly day, SessionType type, double km) => new(day, type, type.ToString(), "", "", km, PaceZone.Easy);

    private static TrainingPlan Written(params PlannedSession[] sessions) => new(Distance.FromKilometres(21.0975), DistanceCategory.HalfMarathon, new DateOnly(2026, 12, 20), TimeSpan.FromHours(1.9),
        Monday,
        new Dictionary<PaceZone, PaceRange> { [PaceZone.Easy] = new(Pace.FromSecondsPerKilometre(330), Pace.FromSecondsPerKilometre(360)) },
        [new PlanWeek(1, Monday, TrainingPhase.Base, false, sessions)],
        []);

    private static TrainingPlan Plan() => Written(Run(Monday, SessionType.Easy, 6), Run(Tuesday, SessionType.Intervals, 9), Run(Thursday, SessionType.Easy, 7), Run(Sunday, SessionType.LongRun, 16));

    private static SavedPlan Saved() => SavedPlan.Create(Guid.NewGuid(), "Club half", new SavedPlanInputs(null, "Club half", 21.1, new DateOnly(2026, 12, 20),
        TimeSpan.FromMinutes(110), [DayOfWeek.Tuesday, DayOfWeek.Sunday], DayOfWeek.Sunday, 30, Experience.Regular, [], Monday));

    private static TrainingPlan Shown(SavedPlan saved, TrainingPlan? written = null) =>
        saved.AsRun(RemainingWeek.Apply(TrainingBreaks.Apply(written ?? Plan(), saved.Breaks), saved.Adjustments));

    private static List<(DateOnly, SessionType)> Days(TrainingPlan plan) => [.. plan.Weeks[0].Sessions.Select(s => (s.Date, s.Type))];

    private static RunOnAnotherDay Match(SavedPlan saved, DateOnly today, DateOnly planned, SessionType type, DateOnly ran)
    {
        var run = RunOnAnotherDay.Of(Shown(saved), today, planned, type, ran, saved.Adjustments);
        saved.PutOnDayRun(run);
        return run;
    }

    private static void Change(SavedPlan saved, DateOnly today, LifeChange change) =>
        saved.ApplyLifeChange(LifeHappens.Propose(Shown(saved), today, change, [], saved.Adjustments).Changes, today);

    [Fact]
    public void A_run_done_on_a_free_day_shows_there_once_and_taking_it_back_leaves_the_plan_as_it_was()
    {
        var saved = Saved();
        var late = Match(saved, Sunday, Tuesday, SessionType.Intervals, Wednesday);
        var early = Match(saved, Sunday, Sunday, SessionType.LongRun, Friday);
        Days(Shown(saved)).ShouldBe([(Monday, SessionType.Easy), (Wednesday, SessionType.Intervals), (Thursday, SessionType.Easy), (Friday, SessionType.LongRun)]);
        Shown(saved).Weeks[0].PlannedKm.ShouldBe(Plan().Weeks[0].PlannedKm);
        // Its pace stays what it was that week.
        early.Session.Target.ShouldBe(Plan().Paces[PaceZone.Easy]);

        saved.TakeOffDayRun(late);
        saved.TakeOffDayRun(early);
        Days(Shown(saved)).ShouldBe(Days(Plan()));
        saved.Adjustments.ShouldBeEmpty();
    }

    [Fact]
    public void Only_a_run_gone_by_moves_to_a_free_day_within_six_days_and_never_one_waiting_elsewhere()
    {
        var saved = Saved();
        void Refused(DateOnly today, DateOnly planned, SessionType type, DateOnly ran) =>
            Should.Throw<DomainException>(() => RunOnAnotherDay.Of(Shown(saved), today, planned, type, ran, saved.Adjustments));
        Refused(Thursday, Tuesday, SessionType.Intervals, Tuesday); // Its own day.
        Refused(Thursday, Tuesday, SessionType.Intervals, Friday); // Tomorrow.
        Refused(Thursday, Sunday, SessionType.LongRun, Wednesday); // Not due yet.
        Refused(Thursday, Monday, SessionType.Easy, Monday.AddDays(-1)); // Before the plan.
        Refused(Thursday, Wednesday, SessionType.Easy, Tuesday); // Nothing planned.
        Refused(Sunday, Tuesday, SessionType.Intervals, Thursday); // A day with its own run.

        // Missed, and set for Friday: Tuesday only keeps the memory of it.
        Change(saved, Wednesday, new(LifeSituation.MissedRun, Tuesday, MoveTo: Friday));
        Refused(Sunday, Tuesday, SessionType.Intervals, Wednesday);
        // Friday's is the real one, and once done it isn't matched again.
        Match(saved, Sunday, Friday, SessionType.Intervals, Wednesday);
        Refused(Sunday, Wednesday, SessionType.Intervals, Friday);
    }

    [Fact]
    public void A_run_moved_onto_the_freed_day_keeps_its_place_and_can_change_like_any_other()
    {
        // Thursday's easy run was done on Wednesday, so Sunday's long run comes forward to Thursday, today.
        var saved = Saved();
        Match(saved, Thursday, Thursday, SessionType.Easy, Wednesday);
        Change(saved, Thursday, new(LifeSituation.MoveRun, Sunday, MoveTo: Thursday));
        List<(DateOnly, SessionType)> expected = [(Monday, SessionType.Easy), (Tuesday, SessionType.Intervals), (Wednesday, SessionType.Easy), (Thursday, SessionType.LongRun)];
        Days(Shown(saved)).ShouldBe(expected);

        // The same when both are the same kind of run: the one that was done is the one that's gone from the day.
        var twin = Written(Run(Tuesday, SessionType.Easy, 5), Run(Thursday, SessionType.Easy, 7));
        var both = Saved();
        both.PutOnDayRun(RunOnAnotherDay.Of(twin, Thursday, Tuesday, SessionType.Easy, Monday, []));
        both.ApplyLifeChange(LifeHappens.Propose(both.AsRun(twin), Tuesday, new(LifeSituation.MoveRun, Thursday, MoveTo: Tuesday), []).Changes, Tuesday);
        Shown(both, twin).Weeks[0].Sessions.Select(s => (s.Date, s.DistanceKm)).ShouldBe([(Monday, 5), (Tuesday, 7)]);
    }

    [Fact]
    public void Breaks_restores_and_a_rebuilt_day_never_lose_the_run_or_plan_it_twice()
    {
        // The long run was brought forward to Wednesday, then really done on Friday.
        var saved = Saved();
        Change(saved, Monday, new(LifeSituation.MoveRun, Sunday, MoveTo: Wednesday));
        Match(saved, Friday, Wednesday, SessionType.LongRun, Friday);
        List<(DateOnly, SessionType)> done = [(Monday, SessionType.Easy), (Tuesday, SessionType.Intervals), (Thursday, SessionType.Easy), (Friday, SessionType.LongRun)];
        Days(Shown(saved)).ShouldBe(done);
        // A break drops the move, so Sunday would have its long run again. It's been done.
        saved.PlanBreak(new(Guid.NewGuid(), Friday, Sunday, BreakReason.Holiday, BreakActivity.Rest), Friday);
        Days(Shown(saved)).ShouldBe(done);
        saved.CancelBreak(saved.Breaks[0].Id, Friday);
        Days(Shown(saved)).ShouldBe(done);

        // Today's run, done yesterday, stays done when a break starts today and when it's cancelled again.
        var early = Saved();
        Match(early, Thursday, Thursday, SessionType.Easy, Wednesday);
        List<(DateOnly, SessionType)> week = [(Monday, SessionType.Easy), (Tuesday, SessionType.Intervals), (Wednesday, SessionType.Easy), (Sunday, SessionType.LongRun)];
        early.PlanBreak(new(Guid.NewGuid(), Thursday, Friday, BreakReason.Holiday, BreakActivity.Rest), Thursday);
        Days(Shown(early)).Where(s => s.Item1 <= Thursday).ShouldBe(week.Take(3));
        early.CancelBreak(early.Breaks[0].Id, Thursday);
        Days(Shown(early)).ShouldBe(week);
        early.RestoreOriginal([Thursday, Wednesday], Thursday);
        Days(Shown(early)).ShouldBe(week);

        // A rebuild gave that day another kind of run. It's still the one that was done, as it was asked for.
        var rebuilt = Written(Run(Monday, SessionType.Easy, 6), Run(Tuesday, SessionType.Intervals, 9), Run(Thursday, SessionType.Recovery, 4), Run(Sunday, SessionType.LongRun, 16));
        Days(Shown(early, rebuilt)).ShouldBe(week);
        // A day the plan fills again belongs to the run that was done there.
        Days(Shown(early, Written([.. Plan().Weeks[0].Sessions, Run(Wednesday, SessionType.Easy, 5)]))).ShouldBe(week);
    }

    [Fact]
    public void The_run_that_was_done_is_known_by_where_it_comes_from_not_by_its_kind()
    {
        // Tuesday's intervals were done on Monday, Thursday's easy run came forward to Tuesday, and that day was then shortened:
        // the change lands on the intervals, which look like a second easy run underneath.
        var written = Written(Run(Tuesday, SessionType.Intervals, 9), Run(Thursday, SessionType.Easy, 5));
        var saved = Saved();
        saved.PutOnDayRun(RunOnAnotherDay.Of(written, Tuesday, Tuesday, SessionType.Intervals, Monday, []));
        Changed(new(Tuesday, Thursday, SessionType.Easy, "Easy", 5, null), new(Tuesday, Tuesday, SessionType.Easy, "Easy", 5, 5, MovedFrom: Thursday));
        Changed(new SessionRevision(Tuesday, Tuesday, SessionType.Easy, "Easy", 5, 2.75));
        Shown(saved, written).Weeks[0].Sessions.Select(s => (s.Date, s.Type, s.DistanceKm)).ShouldBe([(Monday, SessionType.Intervals, 9), (Tuesday, SessionType.Easy, 5)]);

        // Two easy runs were on Thursday, its own and Sunday's, and each was done on another day. Taking the first back
        // returns that one, in whichever order they were matched.
        var easy = Written(Run(Thursday, SessionType.Easy, 7), Run(Sunday, SessionType.Easy, 5));
        var both = Saved();
        var own = RunOnAnotherDay.Of(easy, Thursday, Thursday, SessionType.Easy, Wednesday, []);
        both.PutOnDayRun(own);
        both.ApplyLifeChange([new(Thursday, Sunday, SessionType.Easy, "Easy", 5, null), new(Thursday, Thursday, SessionType.Easy, "Easy", 5, 5, MovedFrom: Sunday)], Thursday);
        both.PutOnDayRun(RunOnAnotherDay.Of(Shown(both, easy), Friday, Thursday, SessionType.Easy, Friday, both.Adjustments));
        both.RanElsewhere[1].Written.ShouldBe(Sunday);
        both.TakeOffDayRun(own);
        Shown(both, easy).Weeks[0].Sessions.Select(s => (s.Date, s.DistanceKm)).ShouldBe([(Thursday, 7), (Friday, 5)]);
        both.PutOnDayRun(own);
        Shown(both, easy).Weeks[0].Sessions.Select(s => (s.Date, s.DistanceKm)).ShouldBe([(Wednesday, 7), (Friday, 5)]);

        void Changed(params SessionRevision[] changes) => saved.ApplyLifeChange(changes, Tuesday);
    }

    [Fact]
    public void A_break_that_makes_the_first_run_back_easier_does_not_plan_a_done_run_again()
    {
        // There's a way back from a break once there was a week before it.
        var hard = Written(Run(Monday, SessionType.Easy, 6), Run(Sunday, SessionType.LongRunRacePace, 16));
        hard = hard with { StartDate = Monday.AddDays(-7), Weeks = [new PlanWeek(1, Monday.AddDays(-7), TrainingPhase.Base, false, [Run(Monday.AddDays(-7), SessionType.Easy, 8), Run(Monday.AddDays(-1), SessionType.LongRun, 14)]), hard.Weeks[0] with { Number = 2 }] };
        var saved = Saved();
        saved.ApplyLifeChange(LifeHappens.Propose(hard, Monday, new(LifeSituation.MoveRun, Sunday, MoveTo: Tuesday), []).Changes, Monday);
        saved.PutOnDayRun(RunOnAnotherDay.Of(Shown(saved, hard), Thursday, Tuesday, SessionType.LongRunRacePace, Thursday, saved.Adjustments));
        saved.PlanBreak(new(Guid.NewGuid(), Friday, Sunday, BreakReason.Illness, BreakActivity.Rest), Thursday);
        TrainingBreaks.Apply(hard, saved.Breaks).Weeks[1].Sessions.Single(s => s.Date == Sunday).Type.ShouldNotBe(SessionType.LongRunRacePace);
        Shown(saved, hard).Weeks[1].Sessions.Select(s => (s.Date, s.Type)).ShouldBe([(Monday, SessionType.Easy), (Thursday, SessionType.LongRunRacePace)]);
    }

    [Fact]
    public void A_private_coach_sees_an_eased_run_on_the_day_it_was_done_while_the_prescription_keeps_its_days()
    {
        PrivateSession Session(DateOnly day, SessionType type) => new(Guid.NewGuid(), day, type, "Session", 7, PaceZone.Easy, []);
        var written = new PrivatePrescription(1, [Session(Tuesday, SessionType.Strength), Session(Tuesday, SessionType.CruiseIntervals), Session(Sunday, SessionType.LongRun)], []);
        var saved = SavedPlan.CreatePrivate(Guid.NewGuid(), "Club half", Saved().Inputs, written);
        saved.PrescriptionAsRun.ShouldBeSameAs(written);
        // Tuesday's reps were made an easy run, then done on Thursday.
        saved.PutOnDayRun(new(Tuesday, Tuesday, Thursday, Run(Tuesday, SessionType.Easy, 6)));
        saved.PrescriptionAsRun!.Sessions.Select(s => (s.Date, s.Type)).ShouldBe([(Tuesday, SessionType.Strength), (Thursday, SessionType.CruiseIntervals), (Sunday, SessionType.LongRun)]);
        saved.Prescription.ShouldBeSameAs(written);
    }

    [Fact]
    public void Two_runs_shuffled_along_come_back_in_either_order()
    {
        List<(DateOnly, SessionType)> after = [(Monday, SessionType.Easy), (Tuesday, SessionType.Easy), (Wednesday, SessionType.Intervals), (Sunday, SessionType.LongRun)];
        foreach (var firstBack in new[] { 0, 1 })
        {
            var saved = Saved();
            RunOnAnotherDay[] runs = [Match(saved, Sunday, Tuesday, SessionType.Intervals, Wednesday), Match(saved, Sunday, Thursday, SessionType.Easy, Tuesday)];
            Days(Shown(saved)).ShouldBe(after);
            saved.TakeOffDayRun(runs[firstBack]);
            saved.TakeOffDayRun(runs[1 - firstBack]);
            Days(Shown(saved)).ShouldBe(Days(Plan()));
        }
    }

    [Fact]
    public void A_run_already_done_is_not_offered_to_be_moved_or_eased_even_without_its_tick()
    {
        var saved = Saved();
        Match(saved, Thursday, Tuesday, SessionType.Intervals, Wednesday);
        Should.Throw<DomainException>(() => LifeHappens.Propose(Shown(saved), Thursday, new(LifeSituation.MissedRun, Wednesday), [], saved.Adjustments));
        Match(saved, Friday, Thursday, SessionType.Easy, Friday);
        LifeHappens.Propose(Shown(saved), Friday, new(LifeSituation.Unwell, Days: 1), [], saved.Adjustments).Changes.ShouldNotContain(c => c.Date == Friday);
    }
}
