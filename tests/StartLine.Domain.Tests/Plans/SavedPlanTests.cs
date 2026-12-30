using StartLine.Domain.Common;
using StartLine.Domain.Plans;

namespace StartLine.Domain.Tests.Plans;

public sealed class SavedPlanTests
{
    private static SavedPlanInputs Catalogue(string slug = "comrades-2027", int goalMinutes = 630) => new(
        slug, null, null, null, TimeSpan.FromMinutes(goalMinutes), [DayOfWeek.Tuesday, DayOfWeek.Sunday], DayOfWeek.Sunday, 40,
        Experience.Regular, [], new DateOnly(2026, 10, 8));

    private static SavedPlanInputs Custom(string name, DateOnly date) => new(
        null, name, 21.1, date, TimeSpan.FromMinutes(110), [DayOfWeek.Tuesday, DayOfWeek.Sunday], DayOfWeek.Sunday, 30,
        Experience.Regular, [], new DateOnly(2026, 10, 8));

    [Fact]
    public void A_runner_has_one_current_plan_at_a_time() => SavedPlan.MaxActivePerRunner.ShouldBe(1);

    [Fact]
    public void A_new_plan_is_the_current_one()
    {
        SavedPlan.Create(Guid.NewGuid(), "Comrades", Catalogue()).Status.ShouldBe(SavedPlanStatus.Active);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void Training_concludes_only_after_race_day(int offset, bool concluded)
    {
        var raceDate = new DateOnly(2026, 11, 14);
        var plan = SavedPlan.Create(Guid.NewGuid(), "Hoka Half", Custom("Hoka Half", raceDate));
        var id = plan.Id;
        plan.Conclude(raceDate.AddDays(offset)).ShouldBe(concluded);
        plan.Status.ShouldBe(concluded ? SavedPlanStatus.Concluded : SavedPlanStatus.Active);
        plan.Id.ShouldBe(id);
        plan.Inputs.RaceDate.ShouldBe(raceDate);
    }

    [Fact]
    public void Concluded_training_stays_immutable_and_cannot_become_current_again()
    {
        var plan = SavedPlan.Create(Guid.NewGuid(), "Hoka Half", Custom("Hoka Half", new(2026, 11, 14)));
        plan.Conclude(new(2026, 11, 15)).ShouldBeTrue();
        plan.Conclude(new(2026, 11, 16)).ShouldBeFalse();
        Should.Throw<DomainException>(() => plan.Update(Custom("Another race", new(2027, 1, 1))));
        Should.Throw<DomainException>(() => plan.Restore());
    }

    [Fact]
    public void A_missing_race_date_does_not_invent_a_conclusion()
    {
        var plan = SavedPlan.Create(Guid.NewGuid(), "Legacy race", Catalogue());
        plan.Conclude(new(2030, 1, 1)).ShouldBeFalse();
        plan.Status.ShouldBe(SavedPlanStatus.Active);
    }

    [Fact]
    public void Changing_the_level_keeps_the_answers_and_drops_single_day_changes_from_then_on()
    {
        var today = new DateOnly(2026, 11, 26);
        var monday = new DateOnly(2026, 11, 30);
        var plan = SavedPlan.Create(Guid.NewGuid(), "Half", Custom("Half", new(2027, 1, 17)));
        SessionRevision Rest(DateOnly date) => new(today, date, SessionType.Easy, "Easy run", 8, null);
        plan.ApplyLifeChange([Rest(new(2026, 11, 28)), Rest(new(2026, 12, 1))], today);
        var before = plan.Inputs;

        plan.ChangeLevel(TrainingLevel.Hard, TrainingLevel.Medium, new(monday, 42, 16), monday);

        plan.Inputs.ShouldBe(before with
        {
            GeneratorVersion = TrainingPlanGenerator.LevelsVersion,
            Level = TrainingLevel.Hard,
            Workouts = TrainingLevel.Medium,
            LevelFrom = monday,
            LevelFromKm = 42,
            LevelFromLongKm = 16,
        });
        plan.Inputs.LevelChange().ShouldBe(new PlanSwitch(monday, 42, 16));
        plan.Adjustments.ShouldHaveSingleItem().Date.ShouldBe(new DateOnly(2026, 11, 28));

        // One way to say it: workouts as hard as the level are left out, and a whole-plan level starts nowhere.
        plan.ChangeLevel(TrainingLevel.Easy, TrainingLevel.Easy, null, monday);
        (plan.Inputs.Workouts, plan.Inputs.LevelFrom, plan.Inputs.LevelChange()).ShouldBe((null, null, null));

        plan.Archive();
        Should.Throw<DomainException>(() => plan.ChangeLevel(TrainingLevel.Hard, null, null, monday));
    }

    [Fact]
    public void Days_kept_ahead_by_a_change_of_level_can_follow_the_plan_again_and_days_gone_by_never_do()
    {
        PlannedSession Run(int day) => new(new(2026, 11, day), SessionType.Easy, "Easy run", "", "", 8, null);
        var past = new PastTraining(new(2026, 11, 30), [new(1, new(2026, 11, 16), TrainingPhase.Build, false, [Run(17)]), new(2, new(2026, 11, 23), TrainingPhase.Build, false, [Run(24), Run(26), Run(28)])]);

        past.Released().ShouldBeSameAs(past);
        var released = (past with { KeptFrom = new(2026, 11, 26), KeptOn = new(2026, 11, 26) }).Released();

        (released.Until, released.KeptFrom).ShouldBe((new DateOnly(2026, 11, 26), null));
        released.Weeks.SelectMany(w => w.Sessions).Select(s => s.Date.Day).ShouldBe([17, 24]);
        (past with { KeptFrom = new(2026, 11, 23) }).Released().Weeks.ShouldHaveSingleItem();
    }

    [Fact]
    public void A_rebuild_has_the_days_a_change_of_level_kept_until_it_is_undone()
    {
        var plan = SavedPlan.Create(Guid.NewGuid(), "Half", Custom("Half", new(2027, 1, 17)));
        var past = new PastTraining(new(2026, 11, 30), []) { KeptFrom = new(2026, 11, 24), KeptOn = new(2026, 11, 24) };
        plan.RememberPast(past);

        plan.Replan(new(new(2026, 11, 26), Setback.Illness));
        plan.Past!.RebuiltFrom.ShouldBe(new DateOnly(2026, 11, 26));
        // Another answer leaves the rebuild where it was.
        plan.Update(plan.Inputs.WithGoal(TimeSpan.FromMinutes(118)));
        plan.Past.RebuiltFrom.ShouldBe(new DateOnly(2026, 11, 26));

        plan.Replan(null);
        plan.Past.ShouldBe(past);
    }

    [Fact]
    public void A_rebuild_brings_a_change_still_ahead_forward_and_undoing_it_puts_the_change_back()
    {
        var (monday, madeFor) = (new DateOnly(2026, 11, 23), new DateOnly(2026, 11, 30));
        SavedPlan Changed(DateOnly made)
        {
            var plan = SavedPlan.Create(Guid.NewGuid(), "Half", Custom("Half", new(2027, 1, 17)));
            plan.RememberPast(new PastTraining(madeFor, []) { KeptFrom = made, KeptOn = made });
            plan.ChangeLevel(TrainingLevel.Hard, null, new(madeFor, 42, 16), madeFor);
            return plan;
        }

        var plan = Changed(monday);
        plan.Replan(new(monday, Setback.Illness));
        plan.Inputs.LevelChange().ShouldBe(new PlanSwitch(monday, 42, 16));
        plan.LevelMadeFor().ShouldBe(madeFor);

        // Weeks later every kept day is history, and it still goes back.
        plan.RememberPast(new PastTraining(new(2026, 12, 10), []));
        plan.Replan(null);
        plan.Inputs.LevelChange().ShouldBe(new PlanSwitch(madeFor, 42, 16));
        plan.RememberPast(new PastTraining(new(2026, 12, 11), []));
        plan.Past!.KeptOn.ShouldBeNull();

        // A rebuild from any later day starts on the same Monday as the change, which stays where it is.
        plan = Changed(monday.AddDays(1));
        plan.Replan(new(monday.AddDays(1), Setback.Illness));
        plan.Inputs.LevelFrom.ShouldBe(madeFor);
        plan.Replan(null);
        plan.Inputs.LevelFrom.ShouldBe(madeFor);
    }

    [Fact]
    public void The_same_race_is_the_same_catalogue_race_or_the_same_named_race_on_the_same_day()
    {
        var comrades = SavedPlan.Create(Guid.NewGuid(), "Comrades", Catalogue());
        comrades.IsForSameRace(Catalogue(goalMinutes: 600)).ShouldBeTrue();
        comrades.IsForSameRace(Catalogue("two-oceans-2027")).ShouldBeFalse();

        var half = SavedPlan.Create(Guid.NewGuid(), "Club half", Custom("Club half", new DateOnly(2027, 3, 7)));
        half.IsForSameRace(Custom(" club half ", new DateOnly(2027, 3, 7))).ShouldBeTrue();
        half.IsForSameRace(Custom("Club half", new DateOnly(2027, 3, 14))).ShouldBeFalse();
        half.IsForSameRace(Catalogue()).ShouldBeFalse();
    }

    [Fact]
    public void Changing_answers_for_the_same_race_updates_the_current_plan_in_place()
    {
        var plan = SavedPlan.Create(Guid.NewGuid(), "Comrades", Catalogue());
        var id = plan.Id;

        plan.Update(Catalogue(goalMinutes: 600));

        plan.Id.ShouldBe(id);
        plan.Inputs.GoalTime.ShouldBe(TimeSpan.FromMinutes(600));
    }

    [Fact]
    public void A_past_plan_is_read_only_until_it_is_made_current_again()
    {
        var plan = SavedPlan.Create(Guid.NewGuid(), "Comrades", Catalogue());
        plan.Archive();

        plan.Status.ShouldBe(SavedPlanStatus.Archived);
        Should.Throw<DomainException>(() => plan.Update(Catalogue(goalMinutes: 600)));

        plan.Restore();
        plan.Status.ShouldBe(SavedPlanStatus.Active);
        plan.Update(Catalogue(goalMinutes: 600));
    }
}
