using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Plans;

/// <summary>
/// What version 5 adds: Easy, Medium and Hard. The rules a level may never break are checked over every kind of runner in one
/// go (<see cref="Everyone"/>); the lengths each level promises are checked on runners with the time, days and pace for them.
/// The older rules hold too (the V5 subclasses of the other generator tests), and versions 1 to 4 are frozen.
/// </summary>
public sealed class EngineV5Tests
{
    private static readonly DateOnly Today = new(2026, 11, 2);
    private static readonly TrainingLevel[] Levels = Enum.GetValues<TrainingLevel>();

    private static DayOfWeek[] Days(int runs) => runs switch
    {
        3 => [DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Sunday],
        4 => [DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Saturday, DayOfWeek.Sunday],
        5 => [DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Saturday, DayOfWeek.Sunday],
        6 => [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Saturday, DayOfWeek.Sunday],
        _ => Enum.GetValues<DayOfWeek>(),
    };

    private static PlanParameters Runner(
        double raceKm, double goalMinutes, int weeks, int runs, double? weeklyKm, TrainingLevel level, TrainingLevel? workouts = null, Experience experience = Experience.Regular) => new(
        Distance.FromKilometres(raceKm), TimeSpan.FromMinutes(goalMinutes), Today.AddDays(7 * weeks - 1), Today, Days(runs), DayOfWeek.Sunday,
        weeklyKm, experience, GeneratorVersion: TrainingPlanGenerator.LevelsVersion, Level: level, Workouts: workouts);

    private static PlanParameters Marathoner(TrainingLevel level, TrainingLevel? workouts = null) => Runner(42.195, 225, 18, 5, 55, level, workouts);

    private static readonly (double Km, double Minutes)[] Races = [(5, 25), (10, 50), (21.0975, 115), (42.195, 239), (56, 360), (90, 600)];

    private static readonly DayOfWeek[][] BunchedDays =
    [
        [DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday],
        [DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday, DayOfWeek.Sunday],
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Sunday],
    ];

    /// <summary>Races, levels, days, distances, plan lengths and experience, crossed; slower goals and awkward run days on top.</summary>
    private static IEnumerable<PlanParameters> Everyone()
    {
        foreach (var (km, minutes) in Races)
        foreach (var level in Levels)
        foreach (var runs in new[] { 3, 4, 5, 6, 7 })
        foreach (var weeklyKm in new double?[] { null, 10, 25, 45, 70, 95 })
        foreach (var weeks in new[] { 6, 12, 18 })
        {
            var experience = (Experience)((runs + weeks / 6) % 3);
            var workouts = (runs + (int)(weeklyKm ?? 0)) % 2 == 0 ? (TrainingLevel?)null : Levels[(runs + weeks) % 3];
            yield return Runner(km, minutes * (runs % 2 == 0 ? 1 : 1.3), weeks, runs, weeklyKm, level, workouts, experience);
        }

        foreach (var (km, minutes) in Races)
        foreach (var level in Levels)
        foreach (var days in BunchedDays)
        {
            yield return Runner(km, minutes, 16, 5, 40, level) with { RunDays = days };
        }
    }

    /// <summary>The same runners with what happens along the way: rebuilds, coach's calls, days away and changes of level.</summary>
    private static IEnumerable<PlanParameters> EveryoneWithChanges()
    {
        foreach (var (km, minutes) in Races)
        foreach (var level in Levels)
        foreach (var (runs, weeklyKm) in new[] { (3, 20.0), (4, 35.0), (5, 55.0), (7, 75.0) })
        {
            var runner = Runner(km, minutes, 16, runs, weeklyKm, level);
            foreach (var setback in Enum.GetValues<Setback>())
            {
                yield return runner with { Replan = new(Today.AddDays(37), setback, setback == Setback.Behind ? weeklyKm * 0.7 : null) };
            }

            yield return runner with { RecoveryWeeks = [Today.AddDays(28)] };
            yield return runner with { StartOn = Today.AddDays(2) };
            yield return runner with { Coaching = Calls(hold: true) };
            yield return runner with { Coaching = Calls(hold: false) };
            foreach (var from in Levels.Where(l => l != level))
            {
                yield return SwitchedFrom(runner with { Level = from }, level, 6);
            }
        }
    }

    // Built once for all the rules below: thousands of plans, and each rule reads every one of them.
    private static readonly Lazy<(PlanParameters P, TrainingPlan Plan)[]> Fresh = new(() => [.. Everyone().AsParallel().AsOrdered().Select(p => (p, TrainingPlanGenerator.Generate(p)))]);
    private static readonly Lazy<(PlanParameters P, TrainingPlan Plan)[]> Changed = new(() => [.. EveryoneWithChanges().AsParallel().AsOrdered().Select(p => (p, TrainingPlanGenerator.Generate(p)))]);

    private static CoachDecision[] Calls(bool hold) =>
    [
        .. Enumerable.Range(1, 11).Select(week => new CoachDecision(
            Today.AddDays(7 * week), CoachVerdict.OnTrack, HoldVolume: hold && week % 3 == 0, DoseStep: week % 3 - 1, CutbackNow: hold && week % 5 == 0,
            [CoachReason.RanAsPlanned], LongRun: hold ? (LongRunFormat)(week % 5) : null)),
    ];

    /// <summary>The runner's plan, made easier or harder from the start of week <paramref name="week"/> (counted from 0).</summary>
    private static PlanParameters SwitchedFrom(PlanParameters before, TrainingLevel to, int week)
    {
        var plan = TrainingPlanGenerator.Generate(before);
        var last = plan.Weeks.Take(week).Last(w => !w.IsCutback);
        return before with { Level = to, Switch = new(plan.Weeks[week].StartDate, last.PlannedKm, LongRun(last).DistanceKm) };
    }

    private static PlannedSession LongRun(PlanWeek week) => week.Sessions.Single(s => WeeklyAssessments.IsLong(s.Type));

    private static bool IsBuilding(PlanWeek week) => week.Phase is TrainingPhase.Base or TrainingPhase.Build or TrainingPhase.Peak;

    private static List<PlanWeek> FullWeeks(TrainingPlan plan) => [.. plan.Weeks.Where(w => IsBuilding(w) && !w.IsCutback)];

    private static List<PlanWeek> BiggestWeeks(TrainingPlan plan) => [.. FullWeeks(plan).TakeLast(3)];

    private static bool IsHard(PlannedSession s) => s.Type is SessionType.Hills or SessionType.Fartlek or SessionType.Intervals or SessionType.Tempo
        or SessionType.CruiseIntervals or SessionType.ProgressionRun or SessionType.RacePace or SessionType.LongRunFastFinish or SessionType.LongRunRacePace;

    private static string Say(PlanParameters p) =>
        $"{p.RaceDistance.Kilometres} km in {p.GoalTime}, {p.RunsPerWeek} runs, {p.CurrentWeeklyKm} km a week, {p.Experience}, {p.Level}/{p.Workouts}, replan {p.Replan?.Setback}, switch {p.Switch}, race {p.RaceDate}, coached {p.Coaching?.Count}, days {string.Join(',', p.RunDays)}";

    [Fact]
    public void No_week_grows_by_more_than_a_tenth_for_anyone()
    {
        var broken = new List<string>();
        foreach (var (p, plan) in Fresh.Value.Concat(Changed.Value))
        {
            var smallest = 5 + (p.RunsPerWeek - 1) * 3;
            var last = (double?)null;
            foreach (var week in plan.Weeks.Where(w => w.Phase != TrainingPhase.RaceWeek))
            {
                if (p.Switch?.From == week.StartDate)
                {
                    // It follows the week the runner had at the old level, not the one the new level would have given.
                    last = p.Switch.FromKm;
                }

                var most = Math.Max(smallest, (last ?? Math.Max(p.CurrentWeeklyKm ?? 1000, smallest)) * 1.1);
                if (week.PlannedKm > most + 0.05 && !(last is null && week.Sessions.Count == 0))
                {
                    broken.Add($"{Say(p)}: week {week.Number} is {week.PlannedKm}, most {most:0.0}");
                }

                // A lighter week, the short week of a mid-week start or of a rebuild: the next one still follows the last full week.
                var isShort = (p.StartOn is not null && week.Number == 1) || (p.Replan is { } replan && week.StartDate <= replan.From && week.StartDate.AddDays(7) > replan.From);
                last = week.IsCutback || isShort ? last : week.PlannedKm;
            }
        }

        broken.ShouldBeEmpty(string.Join('\n', broken.Take(10)));
    }

    [Fact]
    public void No_long_run_is_over_half_its_week_or_a_big_jump_for_anyone()
    {
        var broken = new List<string>();
        foreach (var (p, plan) in Fresh.Value.Concat(Changed.Value))
        {
            var longest = (double?)null;
            foreach (var week in plan.Weeks.Where(w => w.Phase != TrainingPhase.RaceWeek && w.Sessions.Any(s => WeeklyAssessments.IsLong(s.Type))))
            {
                var km = LongRun(week).DistanceKm;
                if (km > 5 && km > week.PlannedKm / 2 + 0.01 && !(p.StartOn is not null && week.Number == 1))
                {
                    broken.Add($"{Say(p)}: week {week.Number} long run {km} of {week.PlannedKm}");
                }

                if (longest is { } before && km > before + Math.Max(2, before * 0.1) + 0.5)
                {
                    broken.Add($"{Say(p)}: week {week.Number} long run {km} after {before}");
                }

                longest = Math.Max(longest ?? 0, km);
            }
        }

        broken.ShouldBeEmpty(string.Join('\n', broken.Take(10)));
    }

    [Fact]
    public void Hard_days_never_outnumber_the_level_or_land_in_lighter_weeks_for_anyone()
    {
        var broken = new List<string>();
        foreach (var (p, plan) in Fresh.Value.Concat(Changed.Value))
        {
            var most = (p.Workouts ?? p.Level) == TrainingLevel.Easy ? 1 : 2;
            foreach (var week in plan.Weeks.Where(w => w.Phase != TrainingPhase.RaceWeek))
            {
                var hard = week.Sessions.Count(IsHard);
                if (hard > (week.IsCutback ? 0 : most))
                {
                    broken.Add($"{Say(p)}: week {week.Number} has {hard} hard days");
                }
            }
        }

        broken.ShouldBeEmpty(string.Join('\n', broken.Take(10)));
    }

    [Fact]
    public void Every_session_adds_up_and_is_a_sensible_length_for_everyone()
    {
        var broken = new List<string>();
        foreach (var (p, plan) in Fresh.Value)
        {
            foreach (var s in plan.Weeks.Where(w => w.Phase != TrainingPhase.RaceWeek).SelectMany(w => w.Sessions).Where(s => s.Type != SessionType.Strength))
            {
                var steps = s.Steps!.Sum(step => Km(step, plan));
                // A 400 m rep is written with a longer jog than it takes, as in every version, so its distance runs high.
                if (Math.Abs(steps - s.DistanceKm) > (s.Shape.RepMetres == 400 ? 3 : Math.Max(1.5, s.DistanceKm * 0.2)) || s.DistanceKm < 3)
                {
                    broken.Add($"{Say(p)}: {s.Date} {s.Type} is {s.DistanceKm} km, steps {steps:0.0}");
                }
            }
        }

        broken.ShouldBeEmpty(string.Join('\n', broken.Take(10)));

        static double Km(SessionStep step, TrainingPlan plan) => step.Kind == StepKind.Repeat ? step.Times * step.Block!.Sum(s => Km(s, plan))
            // Strides and the walks between them are on top of an easy run, as they always were.
            : step.DistanceKm ?? (step.Duration!.Value <= TimeSpan.FromSeconds(20) || step.Zone is null ? 0 : step.Pace!.Midpoint.KilometresIn(step.Duration.Value));
    }

    [Theory]
    // The lengths the levels promise for the biggest weeks of a marathon: recovery, easy, tempo kind, intervals kind, longest run, hard days.
    [InlineData(TrainingLevel.Easy, 5, 6, 6, 8, 7, 9, 5.5, 8, 24, 28, 1)]
    [InlineData(TrainingLevel.Medium, 6, 8, 8, 12, 9, 12, 8, 11, 30, 32, 2)]
    [InlineData(TrainingLevel.Hard, 8, 10, 9, 16, 12, 16, 10, 14, 32, 35, 2)]
    public void A_marathon_reaches_the_lengths_of_its_level(TrainingLevel level, double recoveryFrom, double recoveryTo, double easyFrom, double easyTo,
        double tempoFrom, double tempoTo, double speedFrom, double speedTo, double longFrom, double longTo, int hardDays)
    {
        var plan = TrainingPlanGenerator.Generate(Marathoner(level));
        var runs = BiggestWeeks(plan).SelectMany(w => w.Sessions).ToList();

        runs.Where(s => s.Type == SessionType.Recovery).ShouldAllBe(s => s.DistanceKm >= recoveryFrom && s.DistanceKm <= recoveryTo);
        runs.Where(s => s.Type is SessionType.Easy or SessionType.EasyWithStrides).ShouldAllBe(s => s.DistanceKm >= easyFrom && s.DistanceKm <= easyTo);
        var tempo = FullWeeks(plan).TakeLast(5).SelectMany(w => w.Sessions).Where(s => s.Type is SessionType.Tempo or SessionType.CruiseIntervals).ToList();
        tempo.ShouldNotBeEmpty();
        tempo.ShouldAllBe(s => s.DistanceKm >= tempoFrom && s.DistanceKm <= tempoTo);
        var intervals = FullWeeks(plan).SelectMany(w => w.Sessions).Where(s => s.Type == SessionType.Intervals).ToList();
        intervals.ShouldNotBeEmpty();
        intervals.ShouldAllBe(s => s.DistanceKm >= speedFrom && s.DistanceKm <= speedTo);
        plan.Weeks.Where(IsBuilding).Max(w => LongRun(w).DistanceKm).ShouldBeInRange(longFrom, longTo);
        BiggestWeeks(plan).Max(w => w.Sessions.Count(IsHard)).ShouldBe(hardDays);
    }

    [Theory]
    [InlineData(10, 45, 12, 5, 45, 10, 12, 12, 15, 15, 18)]
    [InlineData(21.0975, 100, 14, 5, 45, 16, 18, 18, 21, 21, 24)]
    [InlineData(56, 320, 20, 7, 70, 30, 34, 35, 38, 38, 42)]
    public void The_longest_run_of_other_races_is_the_level_s(double km, double goalMinutes, int weeks, int runs, double weeklyKm,
        double easyFrom, double easyTo, double mediumFrom, double mediumTo, double hardFrom, double hardTo)
    {
        double Longest(TrainingLevel level) => TrainingPlanGenerator.Generate(Runner(km, goalMinutes, weeks, runs, weeklyKm, level)).Weeks.Where(IsBuilding).Max(w => LongRun(w).DistanceKm);

        Longest(TrainingLevel.Easy).ShouldBeInRange(easyFrom, easyTo);
        Longest(TrainingLevel.Medium).ShouldBeInRange(mediumFrom, mediumTo);
        Longest(TrainingLevel.Hard).ShouldBeInRange(hardFrom, hardTo);
    }

    [Theory]
    [InlineData(TrainingLevel.Easy)]
    [InlineData(TrainingLevel.Medium)]
    [InlineData(TrainingLevel.Hard)]
    public void Someone_running_10_km_a_day_never_gets_less_in_a_full_week_while_the_long_run_builds(TrainingLevel level)
    {
        var plan = TrainingPlanGenerator.Generate(Runner(56, 320, 20, 7, 70, level));
        var everyday = FullWeeks(plan).SelectMany(w => w.Sessions).Where(s => s.Type is SessionType.Easy or SessionType.EasyWithStrides or SessionType.Recovery).ToList();

        everyday.ShouldAllBe(s => s.DistanceKm >= 10);
        LongRun(plan.Weeks[0]).DistanceKm.ShouldBe(15);
        plan.Weeks[0].PlannedKm.ShouldBeLessThanOrEqualTo(77);
        LongRun(FullWeeks(plan)[^1]).DistanceKm.ShouldBeGreaterThanOrEqualTo(level switch { TrainingLevel.Easy => 32, TrainingLevel.Medium => 37, _ => 40 });
    }

    [Fact]
    public void A_harder_level_never_asks_for_less()
    {
        foreach (var (km, minutes) in Races)
        {
            var plans = Levels.Select(level => TrainingPlanGenerator.Generate(Runner(km, minutes, 16, 5, 45, level))).ToList();
            plans.Select(p => p.Weeks.Where(IsBuilding).Max(w => w.PlannedKm)).ShouldBeInOrder(SortDirection.Ascending);
            plans.Select(p => p.Weeks.Where(IsBuilding).Max(w => LongRun(w).DistanceKm)).ShouldBeInOrder(SortDirection.Ascending);
        }
    }

    [Fact]
    public void Long_distances_can_go_with_gentler_workouts()
    {
        var hard = TrainingPlanGenerator.Generate(Marathoner(TrainingLevel.Hard));
        var mixed = TrainingPlanGenerator.Generate(Marathoner(TrainingLevel.Hard, TrainingLevel.Medium));

        FullWeeks(mixed).Max(w => LongRun(w).DistanceKm).ShouldBe(FullWeeks(hard).Max(w => LongRun(w).DistanceKm));
        FullWeeks(mixed).SelectMany(w => w.Sessions).Where(s => s.Type is SessionType.Tempo or SessionType.CruiseIntervals or SessionType.RacePace or SessionType.ProgressionRun).ShouldAllBe(s => s.DistanceKm <= 12);
        TrainingPlanGenerator.Generate(Marathoner(TrainingLevel.Hard, TrainingLevel.Hard)).Weeks.ShouldBeEquivalentTo(hard.Weeks);
    }

    [Fact]
    public void A_level_never_changes_a_pace()
    {
        var paces = TrainingPlanGenerator.Generate(Marathoner(TrainingLevel.Medium)).Paces;
        foreach (var level in Levels)
        foreach (var workouts in Levels)
        {
            TrainingPlanGenerator.Generate(Marathoner(level, workouts)).Paces.ShouldBe(paces);
        }
    }

    [Fact]
    public void An_easy_plan_still_has_both_kinds_of_hard_session()
    {
        var types = FullWeeks(TrainingPlanGenerator.Generate(Marathoner(TrainingLevel.Easy))).SelectMany(w => w.Sessions).Select(s => s.Type).ToHashSet();

        types.ShouldContain(SessionType.Intervals);
        types.ShouldContain(t => t == SessionType.Tempo || t == SessionType.CruiseIntervals);
    }

    [Fact]
    public void A_slower_runner_s_long_run_stops_at_the_time_limit_and_the_plan_says_so()
    {
        var plan = TrainingPlanGenerator.Generate(Runner(42.195, 300, 18, 5, 50, TrainingLevel.Medium));
        var longest = FullWeeks(plan).Max(w => LongRun(w).DistanceKm);

        longest.ShouldBeLessThan(30);
        (longest * plan.Paces[PaceZone.LongRun].Midpoint.SecondsPerKilometre / 60).ShouldBeLessThanOrEqualTo(210);
        plan.Warnings.ShouldContain(w => w.Code == "long-run-time-limit" && w.Message.Contains($"{longest.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} km", StringComparison.Ordinal));
    }

    [Fact]
    public void Too_little_running_for_the_level_is_said_up_front()
    {
        TrainingPlanGenerator.Generate(Runner(42.195, 240, 16, 5, 20, TrainingLevel.Hard)).Warnings.ShouldContain(w => w.Code == "low-volume");
        TrainingPlanGenerator.Generate(Runner(21.0975, 120, 10, 4, 25, TrainingLevel.Hard)).Warnings.ShouldContain(w => w.Code == "level-not-reached");
        TrainingPlanGenerator.Generate(Runner(42.195, 240, 16, 5, null, TrainingLevel.Medium)).Warnings.ShouldContain(w => w.Code == "start-guessed");
    }

    [Theory]
    [InlineData(TrainingLevel.Easy, TrainingLevel.Hard)]
    [InlineData(TrainingLevel.Medium, TrainingLevel.Easy)]
    [InlineData(TrainingLevel.Hard, TrainingLevel.Medium)]
    public void Changing_level_keeps_the_past_the_calendar_and_the_phases(TrainingLevel from, TrainingLevel to)
    {
        // The weeks already run are the application's to keep (PastTraining); the generator keeps everything else in place.
        var before = TrainingPlanGenerator.Generate(Marathoner(from));
        var p = SwitchedFrom(Marathoner(from), to, 6);
        var after = TrainingPlanGenerator.Generate(p);

        after.Weeks.Select(w => (w.Number, w.StartDate, w.Phase, w.IsCutback)).ShouldBe(before.Weeks.Select(w => (w.Number, w.StartDate, w.Phase, w.IsCutback)));
        after.GoalTime.ShouldBe(before.GoalTime);
        after.Paces.ShouldBe(before.Paces);
        var first = after.Weeks[6];
        first.PlannedKm.ShouldBeLessThanOrEqualTo(p.Switch!.FromKm * 1.1 + 0.05);
        FullWeeks(after)[^1].PlannedKm.ShouldBe(FullWeeks(TrainingPlanGenerator.Generate(Marathoner(to)))[^1].PlannedKm, to > from ? 12 : 6);
        if (to < from)
        {
            after.Weeks.Skip(6).Where(IsBuilding).Sum(w => w.PlannedKm).ShouldBeLessThan(before.Weeks.Skip(6).Where(IsBuilding).Sum(w => w.PlannedKm));
        }
    }

    [Fact]
    public void A_change_with_nothing_left_to_change_is_ignored()
    {
        var plain = TrainingPlanGenerator.Generate(Marathoner(TrainingLevel.Easy));
        foreach (var week in plain.Weeks.Where(w => !IsBuilding(w)))
        {
            TrainingPlanGenerator.Generate(Marathoner(TrainingLevel.Easy) with { Switch = new(week.StartDate, 50, 20) }).Weeks.ShouldBeEquivalentTo(plain.Weeks);
        }
    }

    [Fact]
    public void Older_versions_ignore_a_level()
    {
        foreach (var version in Enumerable.Range(TrainingPlanGenerator.OriginalVersion, TrainingPlanGenerator.RacePaceLongRunsVersion))
        {
            var older = Marathoner(TrainingLevel.Medium) with { GeneratorVersion = version };
            TrainingPlanGenerator.Generate(older with { Level = TrainingLevel.Hard, Workouts = TrainingLevel.Easy, Switch = new(Today.AddDays(42), 50, 20) }).Weeks
                .ShouldBeEquivalentTo(TrainingPlanGenerator.Generate(older).Weeks);
        }
    }

    [Theory]
    [InlineData(42.195, 5, 30.0, null, Experience.Regular, TrainingLevel.Easy)]
    [InlineData(42.195, 5, 45.0, null, Experience.Regular, TrainingLevel.Medium)]
    [InlineData(42.195, 5, 60.0, null, Experience.Regular, TrainingLevel.Hard)]
    [InlineData(42.195, 5, 60.0, 12.0, Experience.Regular, TrainingLevel.Medium)]
    [InlineData(42.195, 4, 70.0, null, Experience.Experienced, TrainingLevel.Medium)]
    [InlineData(42.195, 5, 90.0, 30.0, Experience.New, TrainingLevel.Medium)]
    [InlineData(56, 7, 70.0, null, Experience.Regular, TrainingLevel.Hard)]
    [InlineData(56, 7, 70.0, 10.0, Experience.Regular, TrainingLevel.Hard)]
    [InlineData(42.195, 5, null, null, Experience.New, TrainingLevel.Easy)]
    public void The_suggested_level_follows_what_the_runner_does_now(double raceKm, int runs, double? weeklyKm, double? longestKm, Experience experience, TrainingLevel level)
    {
        var suggestion = TrainingPlanGenerator.SuggestLevel(Runner(raceKm, 300, 16, runs, weeklyKm, TrainingLevel.Medium, experience: experience), longestKm);

        suggestion!.Level.ShouldBe(level);
        suggestion.Reason.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Nothing_is_suggested_without_knowing_how_far_someone_runs() =>
        TrainingPlanGenerator.SuggestLevel(Runner(42.195, 240, 16, 5, null, TrainingLevel.Medium)).ShouldBeNull();

    [Fact]
    public void A_plan_s_effort_is_the_longest_of_each_run_in_it()
    {
        var plan = TrainingPlanGenerator.Generate(Marathoner(TrainingLevel.Hard));
        var effort = PlanEffort.Of(plan);

        effort.LongestRunKm.ShouldBeInRange(32, 35);
        effort.BiggestWeekKm.ShouldBe(plan.Weeks.Where(IsBuilding).Max(w => w.PlannedKm));
        effort.HardDays.ShouldBe(2);
        PlanEffort.Of(plan, plan.Weeks[^3].StartDate).LongestRunKm.ShouldBe(0);
    }

    [Fact]
    public void A_level_that_makes_no_sense_is_refused()
    {
        var p = Marathoner(TrainingLevel.Medium);
        Should.Throw<DomainException>(() => TrainingPlanGenerator.Generate(p with { Level = (TrainingLevel)9 }));
        Should.Throw<DomainException>(() => TrainingPlanGenerator.Generate(p with { Workouts = (TrainingLevel)9 }));
        Should.Throw<DomainException>(() => TrainingPlanGenerator.Generate(p with { Switch = new(Today.AddDays(1), 50, 20) }));
        Should.Throw<DomainException>(() => TrainingPlanGenerator.Generate(p with { Switch = new(Today.AddDays(7), 20, 50) }));
    }
}
