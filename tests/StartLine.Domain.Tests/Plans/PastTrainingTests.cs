using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Plans;

public sealed class PastTrainingTests
{
    private static readonly DateOnly Monday = new(2026, 11, 2);
    private static readonly PaceRange Then = new(Pace.FromSecondsPerKilometre(300), Pace.FromSecondsPerKilometre(310));

    private static PlannedSession Run(DateOnly date, string title) => new(date, SessionType.Easy, title, title, title, 8, PaceZone.Easy);

    private static TrainingPlan Plan(string title, int weeks)
    {
        var plan = TrainingPlanGenerator.Generate(new(Distance.HalfMarathon, TimeSpan.FromHours(2), Monday.AddDays(97), Monday,
            [DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Sunday], DayOfWeek.Sunday, 30));
        return plan with
        {
            Weeks = [.. Enumerable.Range(0, weeks).Select(i => new PlanWeek(i + 1, Monday.AddDays(7 * i), TrainingPhase.Base, false,
            [Run(Monday.AddDays((7 * i) + 1), title), Run(Monday.AddDays((7 * i) + 6), title)]))]
        };
    }

    private static PastTraining Remember(TrainingPlan plan, PastTraining? earlier, DateOnly until) =>
        PastTraining.Remember(plan, earlier, until, _ => new Dictionary<PaceZone, PaceRange> { [PaceZone.Easy] = Then });

    [Fact]
    public void Past_weeks_stay_and_the_week_under_way_is_split_at_today()
    {
        var past = Remember(Plan("old", 4), null, Monday.AddDays(9));
        var after = past.Apply(Plan("new", 4));

        after.Weeks.SelectMany(w => w.Sessions).Select(s => s.Title).ShouldBe(["old", "old", "old", "new", "new", "new", "new", "new"]);
        after.Weeks[0].Sessions[0].Target.ShouldBe(Then);
        after.Weeks[1].Sessions[1].Target.ShouldBeNull();
    }

    [Fact]
    public void A_later_change_keeps_what_was_remembered_first_and_never_goes_backwards()
    {
        var first = Remember(Plan("old", 4), null, Monday.AddDays(7));
        var second = Remember(first.Apply(Plan("new", 4)), first, Monday.AddDays(14));
        second.Weeks.SelectMany(w => w.Sessions).Select(s => s.Title).ShouldBe(["old", "old", "new", "new"]);
        Remember(Plan("newest", 4), second, Monday.AddDays(10)).ShouldBe(second);
    }

    [Fact]
    public void Weeks_a_shorter_plan_no_longer_has_are_still_remembered()
    {
        var first = Remember(Plan("old", 4), null, Monday.AddDays(14));
        var later = Plan("new", 4) with { Weeks = [.. Plan("new", 4).Weeks.Skip(1)] };
        Remember(first.Apply(later), first, Monday.AddDays(21)).Weeks.Select(w => w.StartDate).ShouldBe([Monday, Monday.AddDays(7), Monday.AddDays(14)]);
    }
}
