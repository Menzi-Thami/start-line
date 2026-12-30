using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.Coaching;
using StartLine.Application.Features.MyPlans;
using StartLine.Application.Features.Plans;
using StartLine.Application.Features.Races;
using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;

namespace StartLine.Application.Tests.Features;

/// <summary>Easy, Medium and Hard outside the generator: the answers, what's stored, and when a plan may change.</summary>
public sealed class TrainingLevelTests
{
    private static readonly DateOnly Built = new(2026, 10, 8);
    private static readonly DateOnly RaceDay = new(2027, 2, 28);

    private readonly IRaceCatalogue _catalogue = TestRaces.Catalogue();
    private readonly PlanBuilder _builder;
    private readonly GeneratePlanValidator _validator;

    public TrainingLevelTests()
    {
        var time = new FakeTimeProvider(TestRaces.Now);
        _builder = new(_catalogue, time);
        _validator = new(_catalogue, time);
    }

    private static GeneratePlanQuery Marathon(TrainingLevel? level = null, TrainingLevel? workouts = null, int? version = TrainingPlanGenerator.LevelsVersion) => new(
        null, "Synthetic Marathon", 42.195, RaceDay, TimeSpan.FromHours(4),
        [DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Saturday, DayOfWeek.Sunday], DayOfWeek.Sunday, 40,
        PlanFrom: Built, Version: version, Level: level, Workouts: workouts);

    private SavedPlan Saved(GeneratePlanQuery query) =>
        SavedPlan.Create(Guid.NewGuid(), "Marathon", SavedPlanMapping.ToInputs(query, Built, _builder.Build(query).Race));

    private TrainingPlan Now(SavedPlan saved) => _builder.BuildPlan(saved, [], original: true);

    /// <summary>What the preview shows and applying saves.</summary>
    private LevelRules.Start Change(SavedPlan saved, TrainingLevel level, DateOnly today, TrainingLevel? workouts = null)
    {
        var start = LevelRules.Start.Of(Now(saved), today);
        if (start.HasBegun) saved.RememberPast(PlanHistory.Past(_builder, saved, [], today, start.From));
        saved.ChangeLevel(level, workouts, start.Change, start.From);
        return start;
    }

    private static List<string> Sessions(TrainingPlan plan, DateOnly from, DateOnly before) =>
        [.. plan.Weeks.SelectMany(w => w.Sessions).Where(s => s.Date >= from && s.Date < before).Select(s => $"{s.Date} {s.Title} {s.DistanceKm} {s.Detail}")];

    private static double LongKm(PlanWeek week) => week.Sessions.Where(s => WeeklyAssessments.IsLong(s.Type)).Max(s => s.DistanceKm);

    // Race week has the race in it.
    private static double BiggestWeekKm(TrainingPlanDto plan) => plan.Weeks.Where(w => w.Phase is not TrainingPhase.RaceWeek).Max(w => w.PlannedKm);

    // ---- The answers ----

    [Theory]
    [InlineData(TrainingLevel.Easy, null)]
    [InlineData(TrainingLevel.Medium, TrainingLevel.Hard)]
    [InlineData(TrainingLevel.Hard, TrainingLevel.Easy)]
    public void A_level_and_where_it_changed_survive_being_saved_and_read_back(TrainingLevel level, TrainingLevel? workouts)
    {
        var query = Marathon(level, workouts) with { LevelFrom = new DateOnly(2026, 11, 16), LevelFromKm = 48.5, LevelFromLongKm = 18 };

        var read = SavedPlanMapping.ToQuery(Saved(query));

        (read.Version, read.Level, read.Workouts, read.LevelFrom, read.LevelFromKm, read.LevelFromLongKm)
            .ShouldBe((TrainingPlanGenerator.LevelsVersion, level, workouts, new DateOnly(2026, 11, 16), 48.5, 18));
        JsonSerializer.Serialize(_builder.Build(read).Weeks).ShouldBe(JsonSerializer.Serialize(_builder.Build(query).Weeks));
        SavedPlanExportDto.From(Saved(query)).Inputs.Level.ShouldBe(level);
    }

    [Fact]
    public void There_is_one_way_to_store_each_level()
    {
        Saved(Marathon()).Inputs.Level.ShouldBe(TrainingLevel.Medium);
        Saved(Marathon(TrainingLevel.Hard, TrainingLevel.Hard)).Inputs.Workouts.ShouldBeNull();
        var old = Saved(Marathon(version: TrainingPlanGenerator.RacePaceLongRunsVersion)).Inputs;
        (old.Level, old.Workouts, old.LevelFrom, old.LevelFromKm, old.LevelFromLongKm).ShouldBe((null, null, null, null, null));
    }

    [Fact]
    public void An_older_plans_answers_are_written_exactly_as_before_so_its_stamp_holds()
    {
        for (var version = TrainingPlanGenerator.OriginalVersion; version < TrainingPlanGenerator.LevelsVersion; version++)
        {
            var answers = JsonSerializer.Serialize(Saved(Marathon(version: version)).Inputs);
            answers.ShouldNotContain("Level");
            answers.ShouldNotContain("Workouts");
            answers.ShouldEndWith("\"Replan\":null}");
        }
    }

    [Fact]
    public void Version_5_without_a_level_is_medium() =>
        JsonSerializer.Serialize(_builder.Build(Marathon())).ShouldBe(JsonSerializer.Serialize(_builder.Build(Marathon(TrainingLevel.Medium))));

    [Fact]
    public void A_level_must_be_one_of_the_three()
    {
        _validator.Validate(Marathon((TrainingLevel)3)).Errors.Select(e => e.PropertyName).ShouldBe(["Level"]);
        _validator.Validate(Marathon(TrainingLevel.Easy, (TrainingLevel)(-1))).Errors.Select(e => e.PropertyName).ShouldBe(["Workouts"]);
        _validator.Validate(Marathon(TrainingLevel.Easy, TrainingLevel.Hard)).IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(TrainingPlanGenerator.OriginalVersion)]
    [InlineData(TrainingPlanGenerator.RacePaceLongRunsVersion)]
    public void Only_a_version_5_plan_has_a_level(int? version)
    {
        var all = Marathon(TrainingLevel.Easy, TrainingLevel.Hard, version) with { LevelFrom = new DateOnly(2026, 11, 16), LevelFromKm = 40, LevelFromLongKm = 15 };

        _validator.Validate(all).Errors.Select(e => e.PropertyName).ShouldBe(["Level", "Workouts", "LevelFrom", "LevelFromKm", "LevelFromLongKm"], ignoreOrder: true);
        _validator.Validate(Marathon(version: version)).IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData("2026-11-17", 40.0, 15.0, "LevelFrom")] // a Tuesday
    [InlineData(null, 40.0, 15.0, "LevelFrom")]
    [InlineData("2026-11-16", null, 15.0, "LevelFromKm")]
    [InlineData("2026-11-16", 40.0, null, "LevelFromLongKm")]
    [InlineData("2026-11-16", 301.0, 15.0, "LevelFromKm")]
    [InlineData("2026-11-16", 100.0, 61.0, "LevelFromLongKm")]
    [InlineData("2026-11-16", 40.0, 41.0, "LevelFromLongKm")]
    public void Where_a_level_changed_is_a_monday_with_its_week_and_long_run(string? from, double? km, double? longKm, string field)
    {
        var query = Marathon(TrainingLevel.Hard) with
        {
            LevelFrom = from is null ? null : DateOnly.Parse(from, System.Globalization.CultureInfo.InvariantCulture),
            LevelFromKm = km,
            LevelFromLongKm = longKm,
        };

        _validator.Validate(query).Errors.Select(e => e.PropertyName).ShouldBe([field]);
    }

    // ---- Choosing one ----

    [Fact]
    public async Task The_three_levels_show_this_runners_own_numbers()
    {
        var choices = await new CompareLevelsHandler(_builder).Handle(new(Marathon(TrainingLevel.Easy)), CancellationToken.None);

        choices.Levels.Select(l => l.Level).ShouldBe([TrainingLevel.Easy, TrainingLevel.Medium, TrainingLevel.Hard]);
        foreach (var choice in choices.Levels)
        {
            var plan = _builder.Build(Marathon(choice.Level));
            choice.Effort.BiggestWeekKm.ShouldBe(BiggestWeekKm(plan));
            choice.Effort.LongestRunKm.ShouldBe(plan.Weeks.SelectMany(w => w.Sessions).Where(s => WeeklyAssessments.IsLong(s.Type)).Max(s => s.DistanceKm));
            choice.Warnings.ShouldBe(plan.Warnings);
        }

        choices.Levels[0].Effort.BiggestWeekKm.ShouldBeLessThan(choices.Levels[2].Effort.BiggestWeekKm);
        choices.Levels.ShouldAllBe(l => l.SameAs == null);
        choices.Suggested.ShouldBe(TrainingLevel.Medium);
        choices.Reason.ShouldNotBeNull().ShouldContain("40 km a week");
    }

    [Fact]
    public void A_level_says_which_easier_one_it_is_no_bigger_than()
    {
        static LevelChoiceDto Choice(TrainingLevel level, double weekKm, double longKm) => new(level, new(weekKm, longKm, 2, null, null, null, null), []);
        static TrainingLevel?[] Same(double mediumKm, double mediumLongKm, double hardKm, double hardLongKm) =>
            [.. LevelChoiceDto.Compared([Choice(TrainingLevel.Easy, 50, 20), Choice(TrainingLevel.Medium, mediumKm, mediumLongKm), Choice(TrainingLevel.Hard, hardKm, hardLongKm)]).Select(l => l.SameAs)];

        Same(51.5, 20.5, 48.5, 19.5).ShouldBe([null, TrainingLevel.Easy, TrainingLevel.Easy]);
        Same(51.6, 20, 52, 20.5).ShouldBe([null, null, TrainingLevel.Medium]);
        Same(50, 21, 60, 21).ShouldBe([null, null, null]);
    }

    [Fact]
    public async Task The_levels_that_come_out_the_same_for_a_runner_say_so()
    {
        // Seven weeks out on 15 km a week, there's no room for the levels to differ.
        var asked = Marathon() with { DistanceKm = 21.0975, RaceName = "Synthetic Half", RaceDate = new(2026, 11, 29), GoalTime = new(2, 15, 0), CurrentWeeklyKm = 15 };

        var levels = (await new CompareLevelsHandler(_builder).Handle(new(asked), CancellationToken.None)).Levels;

        levels.Select(l => l.SameAs).ShouldBe([null, TrainingLevel.Easy, TrainingLevel.Easy]);
    }

    [Fact]
    public async Task The_comparison_uses_the_workouts_and_holidays_asked_for_and_works_without_a_version()
    {
        var handler = new CompareLevelsHandler(_builder);
        var holiday = new PlannedHoliday(new(2026, 12, 14), new(2026, 12, 28));
        var asked = Marathon(TrainingLevel.Hard, TrainingLevel.Easy) with { Holidays = [holiday] };

        var choices = await handler.Handle(new(asked), CancellationToken.None);
        var plain = await handler.Handle(new(Marathon(version: null) with { CurrentWeeklyKm = null }), CancellationToken.None);

        choices.Levels.ShouldAllBe(l => l.Effort.HardDays <= 1);
        choices.Levels[2].Effort.BiggestWeekKm.ShouldBe(BiggestWeekKm(_builder.Build(asked)));
        plain.Suggested.ShouldBeNull();
        plain.Reason.ShouldBeNull();
        plain.Levels.Count.ShouldBe(3);
    }

    [Theory]
    [InlineData(3, 60, 26, TrainingLevel.Hard)]    // known weeks speak for themselves
    [InlineData(3, 60, 12, TrainingLevel.Medium)]  // but their long runs are short
    [InlineData(2, 60, 26, TrainingLevel.Medium)]  // too few known: the 40 km they typed
    [InlineData(0, 0, 0, TrainingLevel.Medium)]
    public void A_suggestion_goes_by_known_weeks_or_by_what_the_runner_typed(int knownWeeks, double typicalKm, double longestKm, TrainingLevel expected)
    {
        var training = PrivateObservedTraining.Assess(42.195, Built, TestRaces.Now, [], [], [], []).Training
            with
        { CompleteWeeks = knownWeeks, TypicalWeeklyKm = typicalKm, LongestRunKm = longestKm };

        GetPlanLevelHandler.Suggest(_builder.ParametersOf(Marathon()), training).ShouldNotBeNull().Level.ShouldBe(expected);
    }

    [Fact]
    public void Synced_weeks_count_towards_a_suggestion_and_too_few_of_them_do_not()
    {
        var now = new DateTimeOffset(2026, 11, 26, 6, 0, 0, TimeSpan.Zero);
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var id = 1L;
        LevelSuggestion Suggested(int weeks)
        {
            var runs = Enumerable.Range(0, weeks).SelectMany(w => new[] { (0, 12.37), (2, 15.93), (4, 15.7), (6, 20.0) }.Select(r => (Day: new DateOnly(2026, 11, 16).AddDays(r.Item1 - 7 * w), Km: r.Item2)))
                .Select(r => Activity.Record(Guid.NewGuid(), new(new(r.Day.ToDateTime(new(5, 0)), TimeSpan.Zero), ActivityKind.Run,
                    [new(TimeSpan.Zero, 0), new(TimeSpan.FromMinutes(6 * r.Km), r.Km * 1000)], DeviceTotals.None), r.Day, [], ActivityOrigin.Strava(id++, now, false))).ToList();
            return GetPlanLevelHandler.Suggest(_builder.ParametersOf(Marathon()), PrivateObservedTraining.Assess(42.195, today, now, runs, [], [], []).Training).ShouldNotBeNull();
        }

        Suggested(5).Level.ShouldBe(TrainingLevel.Hard);
        Suggested(5).Reason.ShouldContain("64 km a week");
        Suggested(2).Level.ShouldBe(TrainingLevel.Medium);
        Suggested(2).Reason.ShouldContain("40 km a week");
    }

    // ---- Changing it ----

    [Theory]
    [InlineData("2026-11-23", "2026-11-30")] // a Monday waits for the next one
    [InlineData("2026-11-26", "2026-11-30")]
    [InlineData("2026-11-29", "2026-11-30")]
    public void A_change_starts_on_the_next_monday(string today, string expected) =>
        LevelRules.NextMonday(DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture)).ShouldBe(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture));

    [Theory]
    [InlineData(TrainingLevel.Easy)]
    [InlineData(TrainingLevel.Hard)]
    public void Everything_before_the_change_stays_and_everything_after_builds_from_it(TrainingLevel level)
    {
        for (var today = new DateOnly(2026, 11, 2); today < new DateOnly(2027, 1, 11); today = today.AddDays(3))
        {
            var saved = Saved(Marathon(TrainingLevel.Medium));
            var before = Now(saved);

            var start = Change(saved, level, today);

            var after = Now(saved);
            Sessions(after, Built, start.From).ShouldBe(Sessions(before, Built, start.From), $"{today}");
            after.Weeks.Select(w => (w.StartDate, w.Phase, w.IsCutback)).ShouldBe(before.Weeks.Select(w => (w.StartDate, w.Phase, w.IsCutback)));
            after.Paces.ShouldBe(before.Paces);
            // The planned week and long run it grows from, and nothing else.
            var lastTwo = before.Weeks.Where(w => w.StartDate < start.From && !w.IsCutback).TakeLast(2).ToList();
            var fromKm = lastTwo.Max(w => w.PlannedKm);
            saved.Inputs.LevelChange().ShouldBe(new PlanSwitch(start.From, fromKm, lastTwo.Max(LongKm)));
            var next = after.Weeks.First(w => w.StartDate >= start.From && !w.IsCutback);
            next.PlannedKm.ShouldBeLessThanOrEqualTo(fromKm * 1.1 + 0.5, $"{today}");
        }
    }

    [Fact]
    public void A_second_change_the_same_week_replaces_the_first_and_can_put_the_plan_back()
    {
        var today = new DateOnly(2026, 11, 26);
        var saved = Saved(Marathon(TrainingLevel.Medium));
        var once = Saved(Marathon(TrainingLevel.Medium));
        Change(once, TrainingLevel.Easy, today);

        var first = Change(saved, TrainingLevel.Hard, today);
        var second = Change(saved, TrainingLevel.Easy, today.AddDays(2));

        second.Change.ShouldBe(first.Change);
        Sessions(Now(saved), Built, RaceDay).ShouldBe(Sessions(Now(once), Built, RaceDay));
    }

    [Fact]
    public void A_plan_that_hasnt_started_is_rebuilt_whole()
    {
        var saved = Saved(Marathon(TrainingLevel.Medium));

        var start = Change(saved, TrainingLevel.Hard, Built);

        (start.HasBegun, start.Change).ShouldBe((false, null));
        start.From.ShouldBe(new DateOnly(2026, 10, 12));
        saved.Past.ShouldBeNull();
        Sessions(Now(saved), Built, RaceDay).ShouldBe(Sessions(Now(Saved(Marathon(TrainingLevel.Hard))), Built, RaceDay));
    }

    [Fact]
    public void A_short_first_week_is_kept_and_the_rest_starts_afresh()
    {
        // Started today, a Thursday: there's no full week yet to build from.
        var saved = Saved(Marathon(TrainingLevel.Medium) with { StartOn = Built });
        var before = Now(saved);

        var start = Change(saved, TrainingLevel.Hard, Built);

        (start.HasBegun, start.Change).ShouldBe((true, null));
        Sessions(Now(saved), Built, start.From).ShouldBe(Sessions(before, Built, start.From));
        Sessions(Now(saved), start.From, RaceDay).ShouldBe(Sessions(Now(Saved(Marathon(TrainingLevel.Hard) with { StartOn = Built })), start.From, RaceDay));
    }

    [Theory]
    [InlineData(TrainingPlanGenerator.OriginalVersion)]
    [InlineData(TrainingPlanGenerator.SizedVersion)]
    [InlineData(TrainingPlanGenerator.RacePaceLongRunsVersion)]
    public void An_older_plan_can_take_a_level_without_moving_what_has_been_run(int version)
    {
        var today = new DateOnly(2026, 11, 26);
        var saved = Saved(Marathon(version: version));
        var before = Now(saved);
        LevelRules.KeepsItsWeeks(_builder, saved, []).ShouldBeTrue();

        var start = Change(saved, TrainingLevel.Medium, today);

        saved.Inputs.GeneratorVersion.ShouldBe(TrainingPlanGenerator.LevelsVersion);
        Sessions(Now(saved), Built, start.From).ShouldBe(Sessions(before, Built, start.From));
        Sessions(Now(saved), start.From, RaceDay).ShouldNotBe(Sessions(before, start.From, RaceDay));
    }

    [Fact]
    public void An_older_plan_whose_weeks_would_move_keeps_its_shape()
    {
        // A first-version plan starts later when the race is far off; a version 5 one fills those weeks with easy running.
        var saved = Saved(Marathon(version: TrainingPlanGenerator.OriginalVersion) with { RaceDate = RaceDay.AddDays(210), StartOn = Built.AddDays(4) });

        LevelRules.KeepsItsWeeks(_builder, saved, []).ShouldBeFalse();
    }

    [Theory]
    [InlineData(1, LevelRules.TooClose, LevelRules.NoTimeToBuild)]
    [InlineData(2, null, LevelRules.NoTimeToBuild)]
    [InlineData(3, null, LevelRules.NoTimeToBuild)]
    [InlineData(4, null, null)]
    public void Close_to_race_day_it_can_only_get_easier_and_then_not_change_at_all(int buildingWeeks, string? whyNot, string? whyNotHarder)
    {
        var saved = Saved(Marathon(TrainingLevel.Medium));
        var plan = Now(saved);
        var building = plan.Weeks.Where(w => w.Phase is TrainingPhase.Base or TrainingPhase.Build or TrainingPhase.Peak).ToList();
        var today = building[^buildingWeeks].StartDate.AddDays(-4);
        var start = LevelRules.Start.Of(plan, today);

        start.BuildingWeeks.ShouldBe(buildingWeeks);
        LevelRules.WhyNot(saved, start, [], today).ShouldBe(whyNot);
        LevelRules.WhyNotHarder(start, []).ShouldBe(whyNotHarder);
    }

    [Fact]
    public void A_finished_or_past_plan_cannot_change()
    {
        var saved = Saved(Marathon(TrainingLevel.Medium));
        LevelRules.Finish(saved, RaceDay, RaceDay).ShouldBeNull();
        LevelRules.Finish(saved, RaceDay, RaceDay.AddDays(1)).ShouldBe(LevelRules.Finished);
        saved.Archive();
        LevelRules.Finish(saved, RaceDay, Built).ShouldBe(LevelRules.Finished);
    }

    [Theory]
    [InlineData(PainLevel.None, false, null, null)]
    [InlineData(PainLevel.Niggle, false, null, LevelRules.NotYetBack)]
    [InlineData(PainLevel.ChangedRunning, false, LevelRules.NotYetBack, LevelRules.NotYetBack)]
    [InlineData(PainLevel.None, true, LevelRules.NotYetBack, null)]
    public void Pain_or_illness_comes_first(PainLevel pain, bool ill, string? whyNot, string? whyNotHarder)
    {
        var today = new DateOnly(2026, 11, 26);
        var saved = Saved(Marathon(TrainingLevel.Medium));
        var start = LevelRules.Start.Of(Now(saved), today);
        SessionCheckIn[] recent = [SessionCheckIn.Create(saved.Id, today.AddDays(-1), SessionType.Easy, new(CheckInStatus.Done, 4, pain, Ill: ill))];

        LevelRules.WhyNot(saved, start, recent, today).ShouldBe(whyNot);
        LevelRules.WhyNotHarder(start, recent).ShouldBe(whyNotHarder);
    }

    [Theory]
    [InlineData(Setback.MissedTraining, "2026-11-26", true)]
    [InlineData(Setback.MissedTraining, "2026-11-30", false)]
    [InlineData(Setback.Illness, "2026-12-06", true)]
    [InlineData(Setback.Illness, "2026-12-07", false)]
    [InlineData(Setback.Injury, "2026-12-13", true)]
    [InlineData(Setback.Injury, "2026-12-14", false)]
    public void After_a_setback_it_waits_for_the_easy_weeks(Setback setback, string day, bool waits)
    {
        var today = DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture);
        var saved = Saved(Marathon(TrainingLevel.Medium));
        saved.Replan(new(new(2026, 11, 25), setback));

        LevelRules.WhyNot(saved, LevelRules.Start.Of(Now(saved), today), [], today).ShouldBe(waits ? LevelRules.NotYetBack : null);
    }

    [Theory]
    [InlineData("2026-11-23", false)] // planned for the week after next
    [InlineData("2026-12-02", true)]  // it starts this week
    [InlineData("2026-12-08", true)]  // away
    [InlineData("2026-12-20", true)]  // back, and running easily
    [InlineData("2026-12-23", false)]
    public void A_break_and_the_way_back_from_it_come_first(string day, bool waits)
    {
        var today = DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture);
        var saved = Saved(Marathon(TrainingLevel.Medium));
        saved.PlanBreak(new(Guid.NewGuid(), new(2026, 12, 5), new(2026, 12, 15), BreakReason.Holiday, BreakActivity.Rest), Built);

        LevelRules.WhyNot(saved, LevelRules.Start.Of(Now(saved), today), [], today).ShouldBe(waits ? LevelRules.NotYetBack : null);
    }

    [Fact]
    public void A_long_break_counts_as_a_restart_only_once_it_is_over()
    {
        static TrainingBreak Away(DateOnly from, DateOnly back) => new(Guid.NewGuid(), from, back, BreakReason.Holiday, BreakActivity.Rest);
        var today = new DateOnly(2026, 11, 3);
        var saved = Saved(Marathon(TrainingLevel.Medium));
        var usual = LevelRules.Start.Of(Now(saved), today).Change.ShouldNotBeNull();
        saved.PlanBreak(Away(new(2026, 12, 14), new(2027, 1, 14)), Built);

        // Six weeks away, it says nothing about how the runner trains now.
        var start = LevelRules.Start.Of(Now(saved), today);
        LevelRules.WhyNot(saved, start, [], today).ShouldBeNull();
        start.Change.ShouldBe(usual);

        // Once they're back, the weeks before it no longer count.
        saved = Saved(Marathon(TrainingLevel.Medium));
        saved.PlanBreak(Away(new(2026, 10, 19), new(2026, 11, 18)), Built);
        var back = Now(saved);
        LevelRules.WhyNot(saved, LevelRules.Start.Of(back, new(2026, 11, 20)), [], new(2026, 11, 20)).ShouldBe(LevelRules.NotYetBack);
        LevelRules.Start.Of(back, new(2026, 11, 26)).Change.ShouldNotBeNull().FromKm.ShouldBe(back.Weeks.Single(w => w.StartDate == new DateOnly(2026, 11, 23)).PlannedKm);
    }

    [Fact]
    public void A_week_a_break_touched_is_never_where_a_change_starts_from()
    {
        var saved = Saved(Marathon(TrainingLevel.Medium));
        var before = Now(saved);
        var today = new DateOnly(2026, 11, 28);
        // Two full weeks without the break, neither of them this one.
        var usual = before.Weeks.Where(w => w.StartDate < new DateOnly(2026, 11, 23) && !w.IsCutback).TakeLast(2).ToList();
        saved.PlanBreak(new(Guid.NewGuid(), new(2026, 11, 24), new(2026, 11, 27), BreakReason.Holiday, BreakActivity.Rest), new(2026, 11, 23));

        var start = LevelRules.Start.Of(Now(saved), today);

        LevelRules.WhyNot(saved, start, [], today).ShouldBeNull();
        start.Change.ShouldBe(new(new(2026, 11, 30), usual.Max(w => w.PlannedKm), usual.Max(LongKm)));

        // Nor is one of the shorter weeks back after a longer one: the way back is laid over the new weeks as well.
        saved.PlanBreak(new(Guid.NewGuid(), new(2026, 12, 7), new(2026, 12, 21), BreakReason.Holiday, BreakActivity.Rest), today);
        var later = LevelRules.Start.Of(Now(saved), new(2026, 12, 30)).Change.ShouldNotBeNull();
        later.FromKm.ShouldBe(before.Weeks.Where(w => (w.StartDate < new DateOnly(2026, 11, 23) || w.StartDate == new DateOnly(2026, 11, 30)) && !w.IsCutback).TakeLast(2).Max(w => w.PlannedKm));
    }

    [Fact]
    public void Without_one_full_week_clear_of_a_break_a_change_waits_for_it()
    {
        var saved = Saved(Marathon(TrainingLevel.Medium));
        saved.PlanBreak(new(Guid.NewGuid(), new(2026, 10, 13), new(2026, 10, 15), BreakReason.Holiday, BreakActivity.Rest), Built);

        LevelRules.WhyNot(saved, LevelRules.Start.Of(Now(saved), new(2026, 10, 17)), [], new(2026, 10, 17)).ShouldBe(LevelRules.NotYetBack);
        LevelRules.WhyNot(saved, LevelRules.Start.Of(Now(saved), new(2026, 10, 19)), [], new(2026, 10, 19)).ShouldBeNull();
    }

    [Fact]
    public void After_a_rebuild_or_a_restart_by_the_coach_a_change_starts_from_the_weeks_since()
    {
        var saved = Saved(Marathon(TrainingLevel.Medium));
        saved.Replan(new(new(2026, 11, 25), Setback.MissedTraining));
        var rebuilt = Now(saved);

        LevelRules.Start.Of(rebuilt, new(2026, 12, 2)).Change!.FromKm.ShouldBe(rebuilt.Weeks.Single(w => w.StartDate == new DateOnly(2026, 11, 30)).PlannedKm);

        var restart = new CoachDecision(new(2026, 11, 23), CoachVerdict.Struggling, HoldVolume: true, DoseStep: -1, CutbackNow: false, [CoachReason.MissedVolume], WeeklyKm: 25);
        var coached = _builder.BuildPlan(Saved(Marathon(TrainingLevel.Medium)), [restart], paceDate: new(2026, 11, 26), original: true);
        LevelRules.Start.Of(coached, new(2026, 11, 26), [restart]).Change!.FromKm.ShouldBe(coached.Weeks.Single(w => w.StartDate == restart.WeekStart).PlannedKm);
    }

    /// <summary>The levels as the runner's own plan offers them. Nobody is asked about goal-pace running they've logged.</summary>
    private LevelTrial Trial(SavedPlan saved, DateOnly today, params SessionCheckIn[] recent)
    {
        var start = LevelRules.Start.Of(Now(saved), today);
        LevelRules.WhyNot(saved, start, recent, today).ShouldBeNull();
        return new(_builder, new PlanCoach(null!, _builder, new FakeTimeProvider(TestRaces.Now)), saved, null!, [], start, recent, today);
    }

    [Theory]
    [InlineData(TrainingLevel.Easy, null, LevelRules.NoTimeToBuild)]
    [InlineData(TrainingLevel.Easy, TrainingLevel.Hard, null)]
    [InlineData(TrainingLevel.Medium, null, null)]
    public async Task Too_late_to_build_up_an_easy_plan_has_nothing_to_change_to(TrainingLevel level, TrainingLevel? workouts, string? whyNot)
    {
        var saved = Saved(Marathon(level, workouts));
        var today = Now(saved).Weeks.Last(w => w.Phase == TrainingPhase.Peak).StartDate.AddDays(-11);

        var (others, why) = await Trial(saved, today).OthersAsync(CancellationToken.None);

        why.ShouldBe(whyNot);
        others.Select(o => o.Level).ShouldBe(Enum.GetValues<TrainingLevel>().Where(l => l != level));
        others.Where(o => o.Level > level).ShouldAllBe(o => o.WhyNot == LevelRules.NoTimeToBuild);
        others.Where(o => o.Level < level).ShouldAllBe(o => o.WhyNot == null);
        (await Trial(Saved(Marathon(level, workouts)), today).CanGetEasierAsync(CancellationToken.None)).ShouldBe(whyNot is null);
    }

    [Fact]
    public async Task With_a_niggle_an_easy_plan_waits_and_a_harder_one_can_still_get_easier()
    {
        var today = new DateOnly(2026, 11, 26);
        async Task<string?> WhyNot(TrainingLevel level)
        {
            var saved = Saved(Marathon(level));
            return (await Trial(saved, today, SessionCheckIn.Create(saved.Id, today.AddDays(-1), SessionType.Easy, new(CheckInStatus.Done, 4, PainLevel.Niggle))).OthersAsync(CancellationToken.None)).WhyNot;
        }

        (await WhyNot(TrainingLevel.Easy)).ShouldBe(LevelRules.NotYetBack);
        (await WhyNot(TrainingLevel.Hard)).ShouldBeNull();
    }

    [Theory]
    [InlineData(TrainingLevel.Medium, null, TrainingLevel.Hard, null, true)]
    [InlineData(TrainingLevel.Medium, null, TrainingLevel.Easy, null, false)]
    [InlineData(TrainingLevel.Medium, null, TrainingLevel.Easy, TrainingLevel.Hard, true)]
    [InlineData(TrainingLevel.Medium, TrainingLevel.Easy, TrainingLevel.Medium, null, true)]
    [InlineData(TrainingLevel.Hard, null, TrainingLevel.Hard, TrainingLevel.Medium, false)]
    public void More_distance_or_harder_workouts_make_a_plan_harder(TrainingLevel level, TrainingLevel? workouts, TrainingLevel to, TrainingLevel? toWorkouts, bool harder)
    {
        var same = PlanEffort.Of(_builder.BuildPlan(Marathon()));
        LevelRules.IsHarder(Saved(Marathon(level, workouts)).Inputs, to, toWorkouts, same, same).ShouldBe(harder);
    }

    [Fact]
    public void An_older_plan_is_compared_by_what_it_asks()
    {
        var old = Saved(Marathon(version: TrainingPlanGenerator.RacePaceLongRunsVersion));
        var before = PlanEffort.Of(Now(old));
        LevelRules.IsHarder(old.Inputs, TrainingLevel.Hard, null, before, PlanEffort.Of(_builder.BuildPlan(Marathon(TrainingLevel.Hard)))).ShouldBeTrue();
        LevelRules.IsHarder(old.Inputs, TrainingLevel.Easy, null, before, before with { BiggestWeekKm = before.BiggestWeekKm - 10, HardDays = 1 }).ShouldBeFalse();
        // Its long runs would still be longer, whatever it's called.
        LevelRules.IsHarder(old.Inputs, TrainingLevel.Easy, null, before, before with { BiggestWeekKm = before.BiggestWeekKm - 10, LongestRunKm = before.LongestRunKm + 5 }).ShouldBeTrue();
    }

    [Fact]
    public void An_older_marathon_made_harder_can_open_with_more_goal_pace_running_than_a_runner_can_start_from_nothing()
    {
        // What the goal-pace refusal is for: the older plan's long runs haven't built up to the version 5 ones.
        var saved = Saved(Marathon(version: 2) with { RaceDate = new(2026, 12, 27), CurrentWeeklyKm = 25 });
        var before = PlanCoach.NextRacePaceKm(_builder.Build(saved, []), new(2026, 11, 2));

        var start = Change(saved, TrainingLevel.Hard, new(2026, 10, 29));

        before.ShouldBe(4.5);
        start.BuildingWeeks.ShouldBeGreaterThanOrEqualTo(LevelRules.LeastBuildingWeeksToBuildUp);
        var after = PlanCoach.NextRacePaceKm(_builder.Build(saved, []), start.From);
        after.ShouldBe(9);
        LongRunChoice.CanEnterBlocks(before, 0).ShouldBeTrue();
        LongRunChoice.CanEnterBlocks(after, 0).ShouldBeFalse();
    }

    // ---- What happens around it ----

    [Fact]
    public void A_break_later_the_same_week_reaches_the_days_the_change_kept()
    {
        var saved = Saved(Marathon(TrainingLevel.Medium));
        var start = Change(saved, TrainingLevel.Hard, new(2026, 11, 24));
        var before = Now(saved);
        var away = new DateOnly(2026, 11, 26);

        saved.PlanBreak(new(Guid.NewGuid(), away, new(2026, 12, 3), BreakReason.Holiday, BreakActivity.Rest), away.AddDays(-1));

        var after = Now(saved);
        Sessions(after, Built, away).ShouldBe(Sessions(before, Built, away));
        after.Weeks.SelectMany(w => w.Sessions).ShouldNotContain(s => s.Date >= away && s.Date < new DateOnly(2026, 12, 3));
        saved.Inputs.LevelChange().ShouldBe(start.Change);
    }

    [Fact]
    public void A_break_changes_only_its_own_days_and_the_way_back_and_taking_it_back_restores_them()
    {
        var saved = Saved(Marathon(TrainingLevel.Easy));
        var tuesday = new DateOnly(2026, 11, 24);
        Change(saved, TrainingLevel.Hard, tuesday);
        var before = Now(saved);
        var rest = new TrainingBreak(Guid.NewGuid(), new(2026, 11, 26), new(2026, 11, 27), BreakReason.Work, BreakActivity.Rest);

        // Planned the next day, so the day before it is history by then.
        saved.RememberPast(PlanHistory.Past(_builder, saved, [], tuesday.AddDays(1)));
        saved.PlanBreak(rest, tuesday.AddDays(1));

        var after = Now(saved);
        Sessions(after, Built, rest.From).ShouldBe(Sessions(before, Built, rest.From));
        Sessions(after, rest.From, rest.Back).ShouldBeEmpty();
        // Saturday is the first run back, and an easy one as it was. The long run is still the Easy plan's.
        Sessions(after, rest.Back, new(2026, 11, 30)).ShouldBe(Sessions(before, rest.Back, new(2026, 11, 30)));

        // Whatever is changed later that week, the break's own days don't come back by themselves.
        var saturday = PlanHistory.Past(_builder, saved, [], new(2026, 11, 28));
        saved.RememberPast(PlanHistory.Past(_builder, saved, [], rest.From));
        saved.CancelBreak(rest.Id, rest.From);
        Sessions(Now(saved), Built, RaceDay).ShouldBe(Sessions(before, Built, RaceDay));

        saved.PlanBreak(rest, rest.From);
        saved.RememberPast(saturday);
        Sessions(Now(saved), Built, RaceDay).ShouldBe(Sessions(after, Built, RaceDay));
        saved.RememberPast(PlanHistory.Past(_builder, saved, [], new(2026, 11, 30)));
        saved.Past!.KeptFrom.ShouldBeNull();
        Sessions(Now(saved), Built, RaceDay).ShouldBe(Sessions(after, Built, RaceDay));
    }

    [Fact]
    public void Undoing_a_rebuild_brings_back_the_days_the_change_kept_and_leaves_the_ones_gone_by()
    {
        var saved = Saved(Marathon(TrainingLevel.Easy));
        Change(saved, TrainingLevel.Hard, new(2026, 11, 24));
        var before = Now(saved);
        var (ill, better) = (new DateOnly(2026, 11, 26), new DateOnly(2026, 11, 28));
        saved.RememberPast(PlanHistory.Past(_builder, saved, [], ill));
        saved.Replan(new(ill, Setback.Illness));
        Sessions(Now(saved), ill, new(2026, 11, 30)).ShouldAllBe(s => s.Contains(" 0 "));
        var rested = Now(saved);

        saved.RememberPast(PlanHistory.Past(_builder, saved, [], better));
        saved.Replan(null);

        Sessions(Now(saved), Built, better).ShouldBe(Sessions(rested, Built, better));
        Sessions(Now(saved), better, RaceDay).ShouldBe(Sessions(before, better, RaceDay));
    }

    [Fact]
    public void An_edit_after_a_change_starts_with_it_or_today_when_there_was_no_full_week_to_change_from()
    {
        var thursday = Built;
        var goal = TimeSpan.FromHours(4.25);
        // Started today, so the change has nothing to build from: the next edit reaches the rest of this week.
        var early = Saved(Marathon(TrainingLevel.Medium) with { StartOn = thursday });
        Change(early, TrainingLevel.Hard, thursday);
        early.RememberPast(PlanHistory.Past(_builder, early, [], thursday).Released());
        early.Update(early.Inputs with { GoalTime = goal, RunDays = [DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday] });
        Sessions(Now(early), Built, RaceDay).ShouldBe(Sessions(Now(Saved(Marathon(TrainingLevel.Hard) with { StartOn = thursday, GoalTime = goal, RunDays = early.Inputs.RunDays })), Built, RaceDay));

        // Under way, the week was promised as it is, and the edit starts with the change.
        var saved = Saved(Marathon(TrainingLevel.Medium));
        var start = Change(saved, TrainingLevel.Hard, new(2026, 11, 24));
        var before = Now(saved);
        saved.RememberPast(PlanHistory.Past(_builder, saved, [], new(2026, 11, 25)));
        saved.Update(saved.Inputs with { GoalTime = goal, RunDays = [DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday, DayOfWeek.Sunday] });
        Sessions(Now(saved), Built, start.From).ShouldBe(Sessions(before, Built, start.From));
        Now(saved).Weeks.Where(w => w.StartDate >= start.From && w.Phase != TrainingPhase.RaceWeek).SelectMany(w => w.Sessions).Where(s => s.DistanceKm > 0)
            .ShouldAllBe(s => saved.Inputs.RunDays.Contains(s.Date.DayOfWeek));
    }

    [Fact]
    public void The_coach_never_offers_a_step_up_that_changes_nothing()
    {
        var saved = Saved(Marathon(TrainingLevel.Medium));
        var plan = Now(saved);
        PlanWeek WeekWith(CoachDecision call) => _builder.BuildPlan(saved, [call], paceDate: call.WeekStart).Weeks.Single(w => w.StartDate == call.WeekStart);
        static string Hard(PlanWeek week) => string.Join('|', week.Sessions.Where(s => ExpectedEffort.IsHard(s.Type)).Select(s => $"{s.Type} {s.DistanceKm} {s.Detail}"));
        var (kept, dropped) = (0, 0);

        foreach (var (last, week) in plan.Weeks.Zip(plan.Weeks.Skip(1)).Where(w => w.Second.Phase is TrainingPhase.Build or TrainingPhase.Peak && !w.Second.IsCutback))
        {
            var bigger = new CoachDecision(week.StartDate, CoachVerdict.Thriving, false, 1, false, [CoachReason.OneDemandAtATime, CoachReason.TimeTrialNext]);
            var asWritten = bigger with { DoseStep = 0 };

            var call = PlanCoach.WithoutEmptySteps(bigger, 1, week, last, WeekWith);

            var changes = Hard(WeekWith(bigger)) != Hard(WeekWith(asWritten));
            call.DoseStep.ShouldBe(changes ? 1 : 0, $"{week.StartDate}");
            // Nothing asks for more then, so it doesn't say one thing does, unless the week grows by itself.
            call.Reasons.Contains(CoachReason.OneDemandAtATime).ShouldBe(changes || week.PlannedKm > last.PlannedKm + 0.1);
            if (changes) kept++;
            else dropped++;
        }

        (kept > 0, dropped > 0).ShouldBe((true, true));
    }

    [Fact]
    public void A_replan_later_the_same_week_eases_the_days_the_change_kept_and_has_the_last_word()
    {
        var saved = Saved(Marathon(TrainingLevel.Medium));
        var start = Change(saved, TrainingLevel.Hard, new(2026, 11, 24));
        var ill = new DateOnly(2026, 11, 26);

        saved.Replan(new(ill, Setback.Illness));

        var after = Now(saved);
        after.Weeks.SelectMany(w => w.Sessions).ShouldNotContain(s => s.Date >= ill && s.Date < start.From && s.DistanceKm > 0);
        after.Weeks.First(w => w.StartDate == start.From).PlannedKm.ShouldBeLessThan(start.Change!.FromKm);
    }

    /// <summary>What the handler does: keep what's gone by, then rebuild from today, or undo the rebuild.</summary>
    private void Rebuild(SavedPlan saved, DateOnly today, Setback? setback)
    {
        saved.RememberPast(PlanHistory.Past(_builder, saved, [], today));
        saved.Replan(setback is { } why ? new(today, why) : null);
    }

    public static TheoryData<TrainingLevel, Setback, string> RebuildsBeforeAChange()
    {
        var data = new TheoryData<TrainingLevel, Setback, string>();
        foreach (var level in new[] { TrainingLevel.Easy, TrainingLevel.Hard })
            foreach (var setback in new[] { Setback.Illness, Setback.Injury, Setback.MissedTraining })
                foreach (var undone in new[] { "2026-11-23", "2026-11-25", "2026-12-10" })
                    data.Add(level, setback, undone);
        return data;
    }

    [Theory]
    [MemberData(nameof(RebuildsBeforeAChange))]
    public void A_rebuild_on_the_monday_of_a_change_has_the_last_word_until_it_is_undone(TrainingLevel level, Setback setback, string undone)
    {
        var monday = new DateOnly(2026, 11, 23);
        var saved = Saved(Marathon(TrainingLevel.Medium));
        var change = Change(saved, level, monday).Change.ShouldNotBeNull();
        change.From.ShouldBe(monday.AddDays(7));
        var before = Now(saved);
        var share = setback switch { Setback.Illness => 0.6, Setback.Injury => 0.5, _ => 0.8 };

        Rebuild(saved, monday, setback);

        // From a share of what the change started from, and on from there: nothing jumps back a week later.
        var rebuilt = Now(saved);
        var ahead = rebuilt.Weeks.Where(w => w.StartDate >= monday).ToList();
        ahead.ShouldAllBe(w => w.IsReplanned);
        ahead[0].PlannedKm.ShouldBe(change.FromKm * share, tolerance: 2);
        ahead[1].PlannedKm.ShouldBeLessThanOrEqualTo(ahead[0].PlannedKm * 1.1 + 0.5);
        if (setback == Setback.Injury) ahead[1].Sessions.ShouldNotContain(s => ExpectedEffort.IsHard(s.Type));
        Sessions(rebuilt, Built, monday).ShouldBe(Sessions(before, Built, monday));

        // Whatever else is changed meanwhile, undoing it puts the change back where the runner made it.
        var today = DateOnly.Parse(undone, System.Globalization.CultureInfo.InvariantCulture);
        saved.RememberPast(PlanHistory.Past(_builder, saved, [], today));
        saved.Update(saved.Inputs.WithGoal(TimeSpan.FromHours(4.25)));
        saved.Update(saved.Inputs.WithGoal(TimeSpan.FromHours(4)));
        Rebuild(saved, today, null);

        saved.Inputs.LevelChange().ShouldBe(change);
        Sessions(Now(saved), today, RaceDay).ShouldBe(Sessions(before, today, RaceDay));
        Sessions(Now(saved), Built, today).ShouldBe(Sessions(rebuilt, Built, today));
    }

    [Fact]
    public void A_later_rebuild_or_change_of_level_starts_from_where_the_change_really_was()
    {
        var monday = new DateOnly(2026, 11, 23);
        SavedPlan Changed()
        {
            var plan = Saved(Marathon(TrainingLevel.Medium));
            Change(plan, TrainingLevel.Hard, monday);
            return plan;
        }

        // The latest rebuild replaces the one before it, as if that was never made.
        var (once, twice) = (Changed(), Changed());
        Rebuild(twice, monday, Setback.MissedTraining);
        Rebuild(twice, new(2026, 12, 9), Setback.Illness);
        Rebuild(once, new(2026, 12, 9), Setback.Illness);
        twice.Inputs.ShouldBe(once.Inputs with { RunDays = twice.Inputs.RunDays, StrengthDays = twice.Inputs.StrengthDays });
        Sessions(Now(twice), new(2026, 12, 9), RaceDay).ShouldBe(Sessions(Now(once), new(2026, 12, 9), RaceDay));

        // A level chosen after a rebuild is the later of the two, so it isn't brought forward.
        var changedSince = Changed();
        Rebuild(changedSince, monday, Setback.MissedTraining);
        Change(changedSince, TrainingLevel.Easy, new(2026, 12, 9));
        changedSince.Inputs.LevelFrom.ShouldBe(new DateOnly(2026, 12, 14));
        Rebuild(changedSince, new(2026, 12, 21), null);
        changedSince.Inputs.LevelFrom.ShouldBe(new DateOnly(2026, 12, 14));
    }

    [Fact]
    public void A_change_and_a_rebuild_in_a_plans_first_week_survive_an_edit_and_an_undo()
    {
        var first = new DateOnly(2026, 10, 12);
        var saved = Saved(Marathon(TrainingLevel.Medium));
        var change = Change(saved, TrainingLevel.Hard, first).Change.ShouldNotBeNull();
        Rebuild(saved, first, Setback.Illness);
        var sent = SavedPlanMapping.ToQuery(saved) with { GoalTime = TimeSpan.FromHours(4.25) };

        saved.Update(LevelEdits.Keep(_builder, saved, sent, SavedPlanMapping.ToInputs(sent, Built, _builder.Build(sent).Race)));
        Rebuild(saved, first, null);

        saved.Inputs.LevelChange().ShouldBe(change);
    }

    [Fact]
    public void An_app_from_before_levels_edits_a_plan_without_losing_its_level()
    {
        var saved = Saved(Marathon(TrainingLevel.Hard, TrainingLevel.Medium));
        Change(saved, TrainingLevel.Medium, new(2026, 11, 24), TrainingLevel.Easy);
        var change = saved.Inputs.LevelChange().ShouldNotBeNull();

        foreach (var version in new[] { TrainingPlanGenerator.RacePaceLongRunsVersion, TrainingPlanGenerator.LevelsVersion })
        {
            var sent = Marathon(version: version) with { GoalTime = TimeSpan.FromHours(4.25) };
            var kept = LevelEdits.Keep(_builder, saved, sent, SavedPlanMapping.ToInputs(sent, Built, _builder.Build(sent).Race));

            (kept.GeneratorVersion, kept.Level, kept.Workouts, kept.GoalTime).ShouldBe((TrainingPlanGenerator.LevelsVersion, TrainingLevel.Medium, TrainingLevel.Easy, TimeSpan.FromHours(4.25)));
            kept.LevelChange().ShouldBe(change);
        }
    }

    [Fact]
    public void An_ordinary_edit_cannot_change_a_level_or_give_an_older_plan_one()
    {
        void Refused(SavedPlan saved, GeneratePlanQuery sent) =>
            Should.Throw<ConflictException>(() => LevelEdits.Keep(_builder, saved, sent, SavedPlanMapping.ToInputs(sent, Built, _builder.Build(sent).Race)))
                .Message.ShouldBe("Saving over your plan for this race can’t make it easier or harder. Open your saved plan and use Change my plan to see what you can change.");
        var medium = Saved(Marathon(TrainingLevel.Medium));

        Refused(medium, Marathon(TrainingLevel.Hard));
        Refused(medium, Marathon(TrainingLevel.Medium, TrainingLevel.Hard));
        Refused(Saved(Marathon(version: 4)), Marathon());

        var same = Marathon(TrainingLevel.Medium, TrainingLevel.Medium) with { CurrentWeeklyKm = 45 };
        LevelEdits.Keep(_builder, medium, same, SavedPlanMapping.ToInputs(same, Built)).CurrentWeeklyKm.ShouldBe(45);
        var old = Marathon(version: 3);
        LevelEdits.Keep(_builder, Saved(old), old, SavedPlanMapping.ToInputs(old, Built)).GeneratorVersion.ShouldBe(3);
    }

    private static GeneratePlanQuery CalendarRace(TrainingLevel level) =>
        Marathon(level) with { RaceSlug = "comrades-2027", RaceName = null, DistanceKm = null, RaceDate = null, GoalTime = TimeSpan.FromHours(10.5) };

    private void MoveCalendarRace(int days) => _catalogue.FindBySlug("comrades-2027").Returns(TestRaces.Comrades with { Date = TestRaces.Comrades.Date.AddDays(days) });

    private SavedPlanInputs Edited(SavedPlan saved, GeneratePlanQuery sent) =>
        LevelEdits.Keep(_builder, saved, sent, SavedPlanMapping.ToInputs(sent, Built, _builder.Build(sent).Race));

    [Theory]
    [InlineData(0, true)]
    [InlineData(-1, true)]
    [InlineData(7, true)]
    [InlineData(21, true)]
    [InlineData(-84, false)] // the change would now start in the taper
    public void A_moved_race_keeps_the_level_and_where_it_changed_while_there_is_training_left_to_change(int days, bool keepsChange)
    {
        var query = CalendarRace(TrainingLevel.Medium);
        var saved = Saved(query);
        Change(saved, TrainingLevel.Easy, new(2027, 3, 3));
        saved.Inputs.LevelFrom.ShouldNotBeNull();
        MoveCalendarRace(days);

        var kept = Edited(saved, query with { Level = TrainingLevel.Easy });

        kept.Level.ShouldBe(TrainingLevel.Easy);
        kept.LevelChange().ShouldBe(keepsChange ? saved.Inputs.LevelChange() : null);
    }

    [Theory]
    [InlineData(TrainingLevel.Medium)]
    [InlineData(TrainingLevel.Hard)]
    public void A_goal_edit_after_the_race_moved_a_week_does_not_jump_to_the_new_levels_distance(TrainingLevel level)
    {
        var saved = Saved(CalendarRace(TrainingLevel.Easy));
        var change = Change(saved, level, new(2027, 3, 3)).Change.ShouldNotBeNull();
        MoveCalendarRace(7);
        var before = Now(saved).Weeks.Select(w => w.PlannedKm).ToList();

        saved.Update(Edited(saved, SavedPlanMapping.ToQuery(saved) with { GoalTime = new(10, 29, 0) }));

        saved.Inputs.LevelChange().ShouldBe(change);
        Now(saved).Weeks.Select(w => w.PlannedKm).ShouldBe(before, tolerance: 1);
    }

    [Fact]
    public void A_runner_who_moves_the_start_gets_a_plan_written_afresh_at_their_level()
    {
        var saved = Saved(Marathon(TrainingLevel.Medium));
        Change(saved, TrainingLevel.Hard, new(2026, 11, 24));

        foreach (var sent in new[] { Marathon(TrainingLevel.Hard) with { StartOn = new(2026, 11, 2) }, Marathon(TrainingLevel.Hard) with { PlanFrom = new(2026, 10, 27) } })
        {
            var kept = Edited(saved, sent);
            (kept.Level, kept.LevelChange()).ShouldBe((TrainingLevel.Hard, null));
        }
    }

    [Theory]
    [InlineData(TrainingLevel.Easy)]
    [InlineData(TrainingLevel.Hard)]
    public void The_coach_builds_a_version_5_plan_up_to_its_own_level(TrainingLevel level)
    {
        double Most(GeneratePlanQuery query) => TrainingPlanGenerator.MostWeekKm(_builder.ParametersOf(query));
        var usual = TrainingPlanGenerator.UsualPeakKm(Domain.Running.Distance.FromKilometres(42.195), 5, Experience.Regular);

        Most(Marathon(version: TrainingPlanGenerator.RacePaceLongRunsVersion)).ShouldBe(usual);
        (Most(Marathon(level)) > usual).ShouldBe(level == TrainingLevel.Hard);
        Most(Marathon(level)).ShouldNotBe(usual);
    }
}
