using Shouldly;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Plans;

public class PrivateDayChoiceTests
{
    private static readonly DateOnly Start = new(2026, 10, 12);
    private static readonly DateOnly EventDay = Start.AddDays(27);
    private static readonly DateOnly RaceDay = Start.AddDays(55);

    private static PrivateSession Run(DateOnly date, SessionType type, double km, bool? isEvent = null) =>
        new(Guid.NewGuid(), date, type, "Synthetic run", type is SessionType.Easy or SessionType.LongRun ? 4 : 8, PaceZone.Easy, [new(StepKind.Run, km, null, PaceZone.Easy, 360, 420, null, 1, [])], Event: isEvent);

    /// <summary>Eight weeks: Monday and Tuesday easy, Thursday hard, Saturday long. A race on the way in week four, the race itself in week eight.</summary>
    private static PrivatePrescription Plan()
    {
        List<PrivateSession> sessions = [];
        for (var week = 0; week < 8; week++)
        {
            var monday = Start.AddDays(7 * week);
            sessions.Add(Run(monday, SessionType.Easy, 8));
            sessions.Add(Run(monday.AddDays(1), SessionType.Easy, 10));
            if (week is 3 or 7) continue;
            sessions.Add(Run(monday.AddDays(3), week == 4 ? SessionType.Easy : SessionType.Tempo, 11));
            sessions.Add(Run(monday.AddDays(5), SessionType.LongRun, 20));
        }

        sessions.Add(Run(EventDay, SessionType.LongRunRacePace, 42.195, true));
        sessions.Add(Run(RaceDay, SessionType.Race, 56));
        sessions.Add(new(Guid.NewGuid(), Start.AddDays(2), SessionType.Strength, "Synthetic gym", 4, null, [], Gym: GymClass.Upper, DurationMinutes: 40));
        return new(1, sessions, [.. Enum.GetValues<PaceZone>().Select(z => new PrivatePace(z, 360, 420))]);
    }

    private static PrivatePrescription On(DayOfWeek longRun, params DayOfWeek[] days) => PrivateDayChoice.Apply(Plan(), new(days, longRun), Start);
    private static List<PrivateSession> Week(PrivatePrescription plan, int week) =>
        [.. plan.Sessions.Where(s => s.Type != SessionType.Strength && s.Date >= Start.AddDays(7 * week) && s.Date < Start.AddDays(7 * week + 7)).OrderBy(s => s.Date)];

    public static TheoryData<DayOfWeek[], DayOfWeek> Choices => new()
    {
        { [DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Friday, DayOfWeek.Sunday], DayOfWeek.Sunday },
        { [DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday], DayOfWeek.Sunday },
        { [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday], DayOfWeek.Wednesday },
        { [DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday, DayOfWeek.Monday], DayOfWeek.Friday },
    };

    [Theory]
    [MemberData(nameof(Choices))]
    public void Runs_go_to_the_chosen_days_with_nothing_else_changed(DayOfWeek[] days, DayOfWeek longRun)
    {
        var (before, after) = (Plan(), On(longRun, days));
        foreach (var week in new[] { 0, 1, 2, 5, 6 })
        {
            var runs = Week(after, week);
            runs.Count.ShouldBe(4);
            runs.ShouldAllBe(s => days.Contains(s.Date.DayOfWeek));
            runs.Single(s => s.Type == SessionType.LongRun).Date.DayOfWeek.ShouldBe(longRun);
            runs.Sum(s => s.DistanceKm).ShouldBe(Week(before, week).Sum(s => s.DistanceKm));
        }

        var all = after.Sessions.Where(s => s.Type != SessionType.Strength).OrderBy(s => s.Date).ToList();
        all.Select(s => s.Date).ShouldBeUnique();
        all.Zip(all.Skip(1)).ShouldAllBe(p => p.Second.Date.DayNumber - p.First.Date.DayNumber > 1 || !PrivatePrescription.IsHard(p.First) || !PrivatePrescription.IsHard(p.Second));
        after.Sessions.Single(s => s.Type == SessionType.Strength).Date.ShouldBe(Start.AddDays(2));
    }

    [Fact]
    public void Race_weeks_and_the_week_after_an_event_keep_their_dates()
    {
        var (before, after) = (Plan(), On(DayOfWeek.Sunday, DayOfWeek.Wednesday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday));
        foreach (var week in new[] { 3, 4, 7 })
            Week(after, week).Select(s => (s.Date, s.DistanceKm)).ShouldBe(Week(before, week).Select(s => (s.Date, s.DistanceKm)));
        after.Sessions.Single(s => s.Event == true).Date.ShouldBe(EventDay);
    }

    [Fact]
    public void The_hard_run_keeps_away_from_the_long_run_when_the_days_allow_it()
    {
        var hard = Week(On(DayOfWeek.Sunday, DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Saturday, DayOfWeek.Sunday), 1).Single(s => s.Type == SessionType.Tempo);
        hard.Date.DayOfWeek.ShouldBe(DayOfWeek.Thursday);
    }

    [Fact]
    public void A_hard_run_is_not_put_the_morning_after_last_weeks_long_run()
    {
        var plan = Plan();
        plan = plan with { Sessions = [.. plan.Sessions.Where(s => s.Type != SessionType.Easy || s.Date.DayOfWeek != DayOfWeek.Monday)] };
        var moved = PrivateDayChoice.Apply(plan, new([DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Sunday], DayOfWeek.Sunday), Start);
        Week(moved, 1).Single(s => s.Type == SessionType.Tempo).Date.DayOfWeek.ShouldBe(DayOfWeek.Wednesday);
    }

    [Fact]
    public void The_week_after_an_event_keeps_its_dates_when_the_plan_is_opened_after_it()
    {
        var plan = Plan();
        plan = plan with { Sessions = [.. plan.Sessions.Where(s => s.Date > EventDay)] };
        var days = new PrivateDays([DayOfWeek.Wednesday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday], DayOfWeek.Sunday);
        Week(PrivateDayChoice.Apply(plan, days, Start.AddDays(28), EventDay), 4).Select(s => s.Date).ShouldBe(Week(plan, 4).Select(s => s.Date));
        Week(PrivateDayChoice.Apply(plan, days, Start.AddDays(28)), 4).Select(s => s.Date).ShouldNotBe(Week(plan, 4).Select(s => s.Date));
    }

    [Fact]
    public void No_long_run_lands_the_day_before_an_event_whatever_its_effort()
    {
        // A Monday event, written as a gentle one.
        var plan = Plan();
        plan = plan with { Sessions = [.. plan.Sessions.Where(s => s.Date < Start.AddDays(21) || s.Date > EventDay), Run(Start.AddDays(21), SessionType.LongRun, 42.195, true) with { TargetRpe = 5 }] };
        Should.Throw<DomainException>(() => PrivateDayChoice.Apply(plan, new([DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Friday, DayOfWeek.Sunday], DayOfWeek.Sunday), Start)).Message.ShouldContain("day before a race");
        PrivateDayChoice.Apply(plan, new([DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Friday, DayOfWeek.Saturday], DayOfWeek.Saturday), Start).Sessions.Single(s => s.Event == true).Date.ShouldBe(Start.AddDays(21));
    }

    [Fact]
    public void A_week_the_plan_starts_part_way_through_keeps_its_dates()
    {
        var plan = Plan();
        var moved = PrivateDayChoice.Apply(plan, new([DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Friday, DayOfWeek.Sunday], DayOfWeek.Sunday), Start.AddDays(1));
        Week(moved, 0).Select(s => s.Date).ShouldBe(Week(plan, 0).Select(s => s.Date));
        Week(moved, 1).ShouldContain(s => s.Date.DayOfWeek == DayOfWeek.Sunday);
    }

    [Fact]
    public void Too_few_days_a_long_run_on_another_day_or_hard_runs_side_by_side_are_refused()
    {
        Should.Throw<DomainException>(() => On(DayOfWeek.Sunday, DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Sunday)).Message.ShouldContain("at least 4");
        Should.Throw<DomainException>(() => On(DayOfWeek.Saturday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Sunday)).Message.ShouldContain("long run day");
        var hard = Plan();
        hard = hard with { Sessions = [.. hard.Sessions.Select(s => s.Type == SessionType.LongRun ? s with { Type = SessionType.LongRunRacePace, TargetRpe = 8 } : s)] };
        Should.Throw<DomainException>(() => PrivateDayChoice.Apply(hard with { Sessions = [.. hard.Sessions.Where(s => s.Type is SessionType.Tempo or SessionType.LongRunRacePace or SessionType.Race)] },
            new([DayOfWeek.Saturday, DayOfWeek.Sunday], DayOfWeek.Sunday), Start)).Message.ShouldContain("two hard runs");
    }
}
