using StartLine.Domain.Plans;

namespace StartLine.Domain.Tests.Plans;

public sealed class DeclinedGoalTests
{
    private static SavedPlan Plan() => SavedPlan.Create(Guid.NewGuid(), "Half", new SavedPlanInputs(null, "Half", 21.0975, new DateOnly(2027, 2, 7), TimeSpan.FromMinutes(120),
        [DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Sunday], DayOfWeek.Sunday, 30, Experience.Regular, [], new DateOnly(2026, 10, 5)));

    [Theory]
    [InlineData(115, 115, true)]
    [InlineData(115, 114, true)]
    [InlineData(115, 117, true)]
    [InlineData(115, 112, false)]
    [InlineData(115, 126, false)]
    [InlineData(126, 127, true)]
    [InlineData(126, 124, true)]
    [InlineData(126, 129, false)]
    [InlineData(126, 115, false)]
    public void A_no_holds_until_the_evidence_clearly_moves(int declined, int suggested, bool holds)
    {
        var plan = Plan();
        plan.HasDeclined(TimeSpan.FromMinutes(suggested)).ShouldBeFalse();
        plan.DeclineGoal(TimeSpan.FromMinutes(declined));
        plan.HasDeclined(TimeSpan.FromMinutes(suggested)).ShouldBe(holds);
    }

    [Fact]
    public void A_new_goal_makes_it_a_new_question_but_other_changes_do_not()
    {
        var plan = Plan();
        plan.DeclineGoal(TimeSpan.FromMinutes(115));
        plan.Update(plan.Inputs with { CurrentWeeklyKm = 32 });
        plan.HasDeclined(TimeSpan.FromMinutes(115)).ShouldBeTrue();
        plan.Update(plan.Inputs.WithGoal(TimeSpan.FromMinutes(118)));
        plan.HasDeclined(TimeSpan.FromMinutes(115)).ShouldBeFalse();
    }
}
