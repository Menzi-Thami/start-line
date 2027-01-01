using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Notifications;
using StartLine.Domain.Plans;
using StartLine.Domain.Runners;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Plans;

/// <summary>Plan a break: time away is a choice, never a missed session, and the way back never makes up for it.</summary>
public class TrainingBreakTests
{
    private static readonly DateOnly Built = new(2026, 10, 8);
    private static readonly DateOnly RaceDate = new(2027, 2, 28);

    // A Monday in the build, eleven weeks into a 20-week marathon plan.
    private static readonly DateOnly Away = new(2026, 12, 21);

    private static PlanParameters Marathon(IReadOnlyCollection<DateOnly>? recoveryWeeks = null) => new(Distance.Marathon, TimeSpan.FromHours(4), RaceDate, Built,
        [DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Saturday, DayOfWeek.Sunday], DayOfWeek.Sunday, 40,
        StrengthDays: [DayOfWeek.Monday], GeneratorVersion: TrainingPlanGenerator.LatestVersion, RecoveryWeeks: recoveryWeeks);

    private static readonly TrainingPlan Written = TrainingPlanGenerator.Generate(Marathon());

    private static TrainingBreak Break(int days, BreakReason reason = BreakReason.Holiday, BreakActivity activity = BreakActivity.Rest, DateOnly? from = null, IReadOnlyList<DayOfWeek>? on = null) =>
        new(Guid.NewGuid(), from ?? Away, (from ?? Away).AddDays(days), reason, activity, on);

    private static List<PlannedSession> Runs(TrainingPlan plan, DateOnly from, int days) =>
        [.. plan.Weeks.SelectMany(w => w.Sessions).Where(s => s.Date >= from && s.Date < from.AddDays(days) && s.Type is not (SessionType.Strength or SessionType.Race))];

    private static double Km(TrainingPlan plan, DateOnly from, int days = 7) => Runs(plan, from, days).Sum(s => s.DistanceKm);

    public static TheoryData<int, BreakReason, BreakActivity> EveryBreak()
    {
        var data = new TheoryData<int, BreakReason, BreakActivity>();
        foreach (var days in new[] { 1, 3, 4, 7, 10, 14, 21, 28, 40 })
            foreach (var reason in new[] { BreakReason.Holiday, BreakReason.Illness, BreakReason.Injury })
                foreach (var activity in reason == BreakReason.Holiday ? new[] { BreakActivity.Rest, BreakActivity.LightRunning, BreakActivity.MaintainFitness, BreakActivity.Flexible } : [BreakActivity.Rest])
                    data.Add(days, reason, activity);
        return data;
    }

    [Theory]
    [MemberData(nameof(EveryBreak))]
    public void No_break_ever_adds_training_or_touches_the_race_or_the_days_before_it(int days, BreakReason reason, BreakActivity activity)
    {
        var rest = Break(days, reason, activity, on: [DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday]);
        var plan = TrainingBreaks.Apply(Written, [rest]);

        for (var week = Written.StartDate; week < RaceDate; week = week.AddDays(7)) Km(plan, week).ShouldBeLessThanOrEqualTo(Km(Written, week) + 0.01);
        plan.Weeks.Where(w => w.StartDate < Away).ShouldBe(Written.Weeks.Where(w => w.StartDate < Away));
        plan.Weeks[^1].Sessions.Single(s => s.Type == SessionType.Race).ShouldBe(Written.Weeks[^1].Sessions.Single(s => s.Type == SessionType.Race));
        plan.Weeks.SelectMany(w => w.Sessions).ShouldAllBe(s => s.Type == SessionType.Strength || s.DistanceKm > 0);
        // The hard limit on the way back: nobody returns to a longer run or bigger week than the one they left.
        if (days > 3) Km(plan, rest.Back).ShouldBeLessThanOrEqualTo(TrainingBreaks.Before(Written, Away)!.Value.WeekKm + 0.01);
    }

    [Theory]
    [MemberData(nameof(EveryBreak))]
    public void Another_race_on_the_way_stays_as_written_during_and_after_any_break(int days, BreakReason reason, BreakActivity activity)
    {
        var rest = Break(days, reason, activity, on: [DayOfWeek.Wednesday, DayOfWeek.Saturday, DayOfWeek.Sunday]);
        foreach (var day in Runs(Written, Away, days + 15).Select(s => s.Date))
        {
            var with = Written with { Weeks = [.. Written.Weeks.Select(w => w with { Sessions = [.. w.Sessions.Select(s => s.Date == day && s.Type != SessionType.Strength ? s with { Type = SessionType.LongRunRacePace, DistanceKm = 42.195, IsEvent = true } : s)] })] };
            var race = with.Weeks.SelectMany(w => w.Sessions).Single(s => s.IsEvent);
            var after = TrainingBreaks.Apply(with, [rest]);
            Runs(after, day, 1).ShouldHaveSingleItem().ShouldBe(race);
            TrainingBreaks.Forget(after, [rest with { EnteredOn = rest.Back }]).Weeks.SelectMany(w => w.Sessions).ShouldContain(race);
        }
    }

    [Theory]
    [InlineData(1, BreakReturn.Resume)]
    [InlineData(3, BreakReturn.Resume)]
    [InlineData(4, BreakReturn.EaseBack)]
    [InlineData(7, BreakReturn.EaseBack)]
    [InlineData(8, BreakReturn.ReducedWeek)]
    [InlineData(14, BreakReturn.ReducedWeek)]
    [InlineData(15, BreakReturn.RebuildEndurance)]
    [InlineData(28, BreakReturn.RebuildEndurance)]
    [InlineData(29, BreakReturn.Reassess)]
    public void The_longer_the_break_the_gentler_the_way_back(int days, BreakReturn expected) =>
        TrainingBreaks.For(days, BreakReason.Holiday, BreakActivity.Rest).Kind.ShouldBe(expected);

    [Fact]
    public void Each_longer_break_comes_back_to_a_smaller_first_week()
    {
        var back = new[] { 7, 14, 28, 35 }.Select(days => Km(TrainingBreaks.Apply(Written, [Break(days, from: new DateOnly(2027, 1, 18).AddDays(-days))]), new(2027, 1, 18))).ToList();
        back.ShouldBe(back.OrderDescending());
        back.Distinct().Count().ShouldBe(4);
    }

    [Fact]
    public void A_complete_break_has_no_training_at_all()
    {
        var plan = TrainingBreaks.Apply(Written, [Break(10)]);
        plan.Weeks.SelectMany(w => w.Sessions).ShouldNotContain(s => s.Date >= Away && s.Date < Away.AddDays(10));
        plan.IsAway(Away.AddDays(9)).ShouldBeTrue();
        plan.IsAway(Away.AddDays(10)).ShouldBeFalse();
    }

    [Fact]
    public void Light_running_is_a_few_short_easy_runs()
    {
        var runs = Runs(TrainingBreaks.Apply(Written, [Break(7, activity: BreakActivity.LightRunning)]), Away, 7);
        runs.Count.ShouldBe(TrainingBreaks.LightRunsPerWeek);
        runs.ShouldAllBe(s => !LifeHappens.IsHard(s.Type) && s.DistanceKm <= TrainingBreaks.LightRunKm);
    }

    [Fact]
    public void Maintaining_fitness_runs_less_and_keeps_one_hard_session_as_written()
    {
        var plan = TrainingBreaks.Apply(Written, [Break(7, activity: BreakActivity.MaintainFitness)]);
        var hard = Runs(plan, Away, 7).Where(s => ExpectedEffort.IsHard(s.Type)).ToList();
        hard.Count.ShouldBe(1);
        Runs(Written, Away, 7).ShouldContain(hard[0]);
        Km(plan, Away).ShouldBeLessThan(Km(Written, Away) * 0.8);
        Runs(plan, Away, 7).Count.ShouldBe(Runs(Written, Away, 7).Count);
    }

    [Fact]
    public void Flexible_training_only_uses_the_days_the_runner_has()
    {
        var runs = Runs(TrainingBreaks.Apply(Written, [Break(14, activity: BreakActivity.Flexible, on: [DayOfWeek.Monday, DayOfWeek.Friday])]), Away, 14);
        runs.Select(s => s.Date.DayOfWeek).Distinct().Order().ShouldBe([DayOfWeek.Monday, DayOfWeek.Friday]);
        runs.Count.ShouldBe(4);
        runs.ShouldAllBe(s => s.Type == SessionType.Easy && s.DistanceKm <= TrainingBreaks.FlexibleRunKm);
    }

    [Fact]
    public void Training_while_away_makes_the_way_back_shorter()
    {
        TrainingBreaks.For(14, BreakReason.Work, BreakActivity.LightRunning).Kind.ShouldBe(BreakReturn.EaseBack);
        TrainingBreaks.For(14, BreakReason.Work, BreakActivity.MaintainFitness).Kind.ShouldBe(BreakReturn.EaseBack);
        TrainingBreaks.For(14, BreakReason.Work, BreakActivity.Rest).Kind.ShouldBe(BreakReturn.ReducedWeek);
    }

    [Fact]
    public void Illness_and_injury_come_back_by_their_own_slower_rules()
    {
        var (holiday, illness, injury) = (TrainingBreaks.For(7, BreakReason.Holiday, BreakActivity.Rest), TrainingBreaks.For(7, BreakReason.Illness, BreakActivity.Rest), TrainingBreaks.For(7, BreakReason.Injury, BreakActivity.Rest));
        illness.StartShare.ShouldBeLessThan(holiday.StartShare);
        injury.StartShare.ShouldBeLessThan(illness.StartShare);
        (holiday.EasyDays, illness.EasyDays, injury.EasyDays).ShouldBe((4, 7, 14));

        var rest = Break(3, BreakReason.Injury);
        var plan = TrainingBreaks.Apply(Written, [rest]);
        Runs(plan, rest.Back, 14).ShouldAllBe(s => !ExpectedEffort.IsHard(s.Type));
        Runs(plan, rest.Back, 21).Take(3).ShouldAllBe(s => s.DistanceKm <= LifeHappens.ComebackCapKm);
        Should.Throw<DomainException>(() => TrainingBreaks.EnsureValid(Break(7, BreakReason.Illness, BreakActivity.LightRunning), RaceDate, []));
    }

    [Fact]
    public void Hard_sessions_wait_and_the_weeks_after_grow_gradually()
    {
        var rest = Break(14);
        var plan = TrainingBreaks.Apply(Written, [rest]);
        Runs(plan, rest.Back, 7).ShouldAllBe(s => !ExpectedEffort.IsHard(s.Type) && s.Type != SessionType.LongRunFastFinish && s.Type != SessionType.LongRunRacePace);
        var before = TrainingBreaks.Before(Written, Away)!.Value;
        Km(plan, rest.Back).ShouldBeInRange(before.WeekKm * 0.55, before.WeekKm * 0.65 + 0.01);
        Km(plan, rest.Back.AddDays(7)).ShouldBeLessThanOrEqualTo(before.WeekKm * 0.8 + 0.01);
        Runs(plan, rest.Back, 7).Max(s => s.DistanceKm).ShouldBeLessThanOrEqualTo(before.LongestKm * 0.65 + 0.01);
    }

    [Fact]
    public void Someone_running_less_than_planned_comes_back_to_less()
    {
        var full = Km(TrainingBreaks.Apply(Written, [Break(14)]), Away.AddDays(14));
        var less = Km(TrainingBreaks.Apply(Written, [Break(14) with { FitnessShare = 0.75 }]), Away.AddDays(14));
        less.ShouldBeInRange(full * 0.65, full * 0.8);
    }

    [Fact]
    public void Fitness_is_what_was_recorded_when_enough_runs_say()
    {
        var sessions = Runs(Written, Written.StartDate, 28);
        RunEvidence Ran(PlannedSession s, double? km) => new(s, new CheckInAnswers(CheckInStatus.Done, null, DistanceKm: km));
        TrainingBreaks.FitnessShare([.. sessions.Select(s => Ran(s, s.DistanceKm * 0.75))], 0).ShouldBe(0.75);
        TrainingBreaks.FitnessShare([.. sessions.Select(s => Ran(s, s.DistanceKm * 2))], 0).ShouldBe(1);
        // Ticked off without a distance: that says they ran, not how far.
        TrainingBreaks.FitnessShare([.. sessions.Select((s, i) => Ran(s, i % 2 == 0 ? s.DistanceKm * 0.5 : null))], 0).ShouldBe(1);
    }

    [Fact]
    public void Needing_more_time_counts_the_whole_time_away()
    {
        var first = Break(14);
        var more = Break(3, from: first.Back.AddDays(1));
        TrainingBreaks.For(more, [first, more]).Kind.ShouldBe(BreakReturn.RebuildEndurance);
        var later = Break(3, from: first.Back.AddDays(20));
        TrainingBreaks.For(later, [first, later]).Kind.ShouldBe(BreakReturn.Resume);
    }

    [Fact]
    public void A_goal_is_judged_on_the_training_that_is_left()
    {
        var recent = new RecentResult(Distance.HalfMarathon, new TimeSpan(1, 58, 0), Away.AddDays(-20));
        GoalOutlook After(int days) => TrainingPlanGenerator.AssessGoal(Marathon(), days == 0 ? Written : TrainingBreaks.Apply(Written, [Break(days)]), Away, recent, Written);
        ((int)After(35).Feasibility).ShouldBeGreaterThan((int)After(0).Feasibility);
        After(3).Feasibility.ShouldBe(After(0).Feasibility);
        After(10).Reasons.ShouldContain(r => r.Code == "training-break");
        After(0).Reasons.ShouldNotContain(r => r.Code == "training-break");
    }

    [Fact]
    public void Reminders_stop_while_away_and_start_again_after()
    {
        var plan = TrainingBreaks.Apply(Written, [Break(7, activity: BreakActivity.LightRunning)]);
        var device = PushSubscription.Start(Guid.NewGuid(), new string('a', PushSubscription.DeviceKeyLength), new ProtectedPushAddress("e", "k", "a"), new(6, 0), true, new(2026, 10, 8, 0, 0, 0), daily: true);
        for (var day = Away; day < Away.AddDays(7); day = day.AddDays(1)) Reminders.DueDay(device, plan, day.ToDateTime(new(9, 0))).ShouldBeNull();
        DateOnly.FromDateTime(Reminders.NextDue(device, plan, Away.ToDateTime(new(9, 0)))!.Value).ShouldBe(Away.AddDays(7));
        Reminders.DueDay(device, Written, Away.ToDateTime(new(9, 0))).ShouldBe(Away);
    }

    [Fact]
    public void A_holiday_known_from_the_start_is_the_recovery_week()
    {
        var holiday = new DateOnly(2026, 11, 23);
        Written.Weeks.Single(w => w.StartDate == holiday).IsCutback.ShouldBeFalse();
        var plan = TrainingPlanGenerator.Generate(Marathon([holiday]));
        plan.Weeks.Single(w => w.StartDate == holiday).IsCutback.ShouldBeTrue();
        // The count to the next one starts again, so the runner never gets two easier weeks close together.
        plan.Weeks.Where(w => w.StartDate > holiday && w.StartDate < holiday.AddDays(28)).ShouldAllBe(w => !w.IsCutback);
        plan.Weeks.Single(w => w.StartDate == holiday.AddDays(28)).IsCutback.ShouldBeTrue();
        // Weeks outside the build don't change the pattern.
        TrainingPlanGenerator.Generate(Marathon([RaceDate.AddDays(30)])).Weeks.Select(w => w.PlannedKm).ShouldBe(Written.Weeks.Select(w => w.PlannedKm));
    }

    [Fact]
    public void A_saved_plan_only_changes_breaks_that_are_not_over()
    {
        var saved = SavedPlan.Create(Guid.NewGuid(), "Marathon", new SavedPlanInputs(null, "Marathon", 42.195, RaceDate, TimeSpan.FromHours(4),
            [DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Sunday], DayOfWeek.Sunday, 40, Experience.Regular, [], Built));
        var rest = Break(10);
        Should.Throw<DomainException>(() => saved.PlanBreak(rest, Away.AddDays(1)));
        saved.PlanBreak(rest, Away.AddDays(-5));
        Should.Throw<DomainException>(() => saved.PlanBreak(Break(3, from: Away.AddDays(8)), Away));
        Should.Throw<DomainException>(() => saved.PlanBreak(Break(3, from: RaceDate.AddDays(-1)), Away));

        // Back early on day five, or for longer; the first day has gone and stays.
        saved.PlanBreak(rest with { Back = Away.AddDays(4) }, Away.AddDays(4));
        saved.Breaks.Single().Length.ShouldBe(4);
        saved.PlanBreak(rest with { Back = Away.AddDays(12) }, Away.AddDays(4));
        Should.Throw<DomainException>(() => saved.PlanBreak(rest with { From = Away.AddDays(1) }, Away.AddDays(4)));
        Should.Throw<DomainException>(() => saved.CancelBreak(rest.Id, Away.AddDays(4)));
        Should.Throw<DomainException>(() => saved.PlanBreak(rest with { Back = Away.AddDays(30) }, Away.AddDays(13)));
        Should.Throw<DomainException>(() => saved.WelcomeBack(rest.Id, Away.AddDays(11)));
        saved.WelcomeBack(rest.Id, Away.AddDays(12));
        saved.Breaks.Single().WelcomedBack.ShouldBe(Away.AddDays(12));
    }

    [Theory]
    [InlineData(BreakActivity.Rest)]
    [InlineData(BreakActivity.LightRunning)]
    [InlineData(BreakActivity.Flexible)]
    public void A_break_entered_late_keeps_what_was_run_and_asks_for_nothing_on_days_gone_by(BreakActivity activity)
    {
        // Ran on Tuesday, then nothing. Entered on the Saturday, back a week later.
        var tuesday = Away.AddDays(1);
        var rest = Break(12, activity: activity, on: [DayOfWeek.Monday, DayOfWeek.Friday]) with { EnteredOn = Away.AddDays(5), Ran = [tuesday] };
        var plan = TrainingBreaks.Apply(Written, [rest]);

        Runs(plan, Away, 5).ShouldBe(Runs(Written, tuesday, 1));
        // The days ahead of it follow the activity as usual.
        Runs(plan, Away.AddDays(5), 7).Count.ShouldBeGreaterThan(activity == BreakActivity.Rest ? -1 : 0);
        // The past is laid back over the plan as it was remembered, and the untrained days come out of it again.
        TrainingBreaks.Forget(Written, [rest]).Weeks.SelectMany(w => w.Sessions).Where(s => s.Date >= Away && s.Date < Away.AddDays(5)).Select(s => s.Date).Distinct().ShouldBe([tuesday]);
        TrainingBreaks.Forget(Written, [Break(12)]).ShouldBeSameAs(Written);
    }

    [Fact]
    public void A_week_the_coach_read_as_short_is_forgiven_once_it_turns_out_to_be_a_break_but_pain_is_not()
    {
        var after = Away.AddDays(7);
        var paced = CoachDecision.AsPlanned(after, CoachVerdict.Struggling, CoachReason.MissedVolume) with { HoldVolume = true, CutbackNow = true, PaceFactor = 1.02 };
        var hurt = CoachDecision.AsPlanned(after, CoachVerdict.Hurting, CoachReason.Pain, CoachReason.MissedVolume);

        var forgiven = TrainingBreaks.Forgive([paced], [Break(5)])[0];
        forgiven.Verdict.ShouldBe(CoachVerdict.OnTrack);
        forgiven.Reasons.ShouldBe([CoachReason.BackFromABreak]);
        (forgiven.HoldVolume, forgiven.CutbackNow, forgiven.PaceFactor).ShouldBe((false, false, 1.02));
        TrainingBreaks.Forgive([hurt], [Break(5)])[0].ShouldBe(hurt);
        TrainingBreaks.Forgive([paced], [Break(5, from: Away.AddDays(14))])[0].ShouldBe(paced);
    }
}
