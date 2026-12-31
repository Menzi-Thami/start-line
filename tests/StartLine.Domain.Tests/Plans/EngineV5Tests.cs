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
            // A third hard day, the long run, only in a Hard plan for someone with the days and the experience for it.
            var most = (p.Workouts ?? p.Level) switch
            {
                TrainingLevel.Easy => 1,
                TrainingLevel.Hard when p.RunsPerWeek >= 5 && p.Experience != Experience.New && plan.Category != DistanceCategory.Marathon => 3,
                _ => 2,
            };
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
    [InlineData(220)]
    [InlineData(240)]
    [InlineData(300)]
    public void Marathon_taper_reduces_actual_running_for_three_weeks_excluding_race_day(int minutes)
    {
        foreach (var level in Levels)
        {
            var plan = TrainingPlanGenerator.Generate(Runner(42.195, minutes, 18, 5, 55, level));
            var end = plan.Weeks.TakeLast(4).ToArray();
            end[1].Phase.ShouldBe(TrainingPhase.Taper);
            end[2].Phase.ShouldBe(TrainingPhase.Taper);
            end[3].Phase.ShouldBe(TrainingPhase.RaceWeek);
            var km = end.Select(w => w.Sessions.Where(s => s.Type is not (SessionType.Race or SessionType.Strength)).Sum(s => s.DistanceKm)).ToArray();
            for (var i = 1; i < km.Length; i++)
                km[i].ShouldBeLessThan(km[i - 1], $"{level}, {minutes} minutes, week {end[i].Number}");

            var longest = plan.Weeks.Where(IsBuilding).Max(w => LongRun(w).DistanceKm);
            var time = longest * plan.Paces[PaceZone.LongRun].Midpoint.SecondsPerKilometre / 60;
            time.ShouldBeLessThanOrEqualTo(level == TrainingLevel.Easy ? 195d : 210d);
            LongRun(end[1]).DistanceKm.ShouldBeLessThan(longest);
            LongRun(end[2]).DistanceKm.ShouldBeLessThan(LongRun(end[1]).DistanceKm);
        }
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
    [InlineData(TrainingLevel.Medium)]
    [InlineData(TrainingLevel.Hard)]
    public void Someone_running_10_km_a_day_never_gets_less_in_a_full_week_while_the_long_run_builds(TrainingLevel level)
    {
        var plan = TrainingPlanGenerator.Generate(Runner(56, 320, 20, 7, 70, level));
        var everyday = FullWeeks(plan).SelectMany(w => w.Sessions).Where(s => s.Type is SessionType.Easy or SessionType.EasyWithStrides or SessionType.Recovery).ToList();

        everyday.ShouldAllBe(s => s.DistanceKm >= 10);
        LongRun(plan.Weeks[0]).DistanceKm.ShouldBe(15);
        plan.Weeks[0].PlannedKm.ShouldBeLessThanOrEqualTo(77);
        LongRun(FullWeeks(plan)[^1]).DistanceKm.ShouldBeGreaterThanOrEqualTo(level == TrainingLevel.Medium ? 37 : 40);
    }

    private static void ShouldHold(IEnumerable<string> broken)
    {
        var all = broken.ToList();
        all.ShouldBeEmpty($"{all.Count} broken:\n" + string.Join('\n', all.Take(12)));
    }

    /// <summary>Each full training week with the full one before it. A rebuild or a change of level starts a new row.</summary>
    private static IEnumerable<(PlanWeek Before, PlanWeek Week)> InARow(TrainingPlan plan)
    {
        var full = FullWeeks(plan);
        return full.Zip(full.Skip(1));
    }

    [Fact]
    public void A_lighter_week_is_lighter_than_the_week_before_it_but_not_by_half()
    {
        ShouldHold(
            from x in Fresh.Value
            from i in Enumerable.Range(1, x.Plan.Weeks.Count - 1)
            let week = x.Plan.Weeks[i]
            where week.IsCutback && !x.Plan.Weeks[i - 1].IsCutback
            let share = week.PlannedKm / x.Plan.Weeks[i - 1].PlannedKm
            let smallest = 5 + (x.P.RunsPerWeek - 1) * 3
            where share > 0.9 && week.PlannedKm > smallest + 8 || share < 0.68
            select $"{Say(x.P)}: week {week.Number} is {week.PlannedKm} after {x.Plan.Weeks[i - 1].PlannedKm}");
    }

    [Fact]
    public void The_long_run_never_goes_backwards_in_a_full_week()
    {
        ShouldHold(
            from x in Fresh.Value
            from pair in InARow(x.Plan)
            let km = LongRun(pair.Week).DistanceKm
            // Nobody runs 18 km and more every time out; with sessions capped for sense, such weeks can only add up to so much.
            where !(x.P.CurrentWeeklyKm / x.P.RunsPerWeek > 18)
            where km < LongRun(pair.Before).DistanceKm - 1.5
            select $"{Say(x.P)}: week {pair.Week.Number} long run {km} after {LongRun(pair.Before).DistanceKm}");
    }

    [Fact]
    public void A_daily_runner_s_weeks_never_shrink_on_medium_or_hard()
    {
        ShouldHold(
            from x in Fresh.Value
            where x.P.RunsPerWeek >= 6 && x.P.Level != TrainingLevel.Easy
            from pair in InARow(x.Plan)
            where pair.Week.PlannedKm < pair.Before.PlannedKm * 0.89
            select $"{Say(x.P)}: week {pair.Week.Number} is {pair.Week.PlannedKm} after {pair.Before.PlannedKm}");
    }

    [Fact]
    public void Hard_long_runs_have_an_easy_one_between_them_on_easy_and_medium()
    {
        static bool IsHardLong(PlanWeek w) => LongRun(w).Type != SessionType.LongRun;
        ShouldHold(
            from x in Fresh.Value
            where (x.P.Workouts ?? x.P.Level) != TrainingLevel.Hard
            from i in Enumerable.Range(1, x.Plan.Weeks.Count - 1)
            where IsBuilding(x.Plan.Weeks[i]) && IsHardLong(x.Plan.Weeks[i]) && IsHardLong(x.Plan.Weeks[i - 1])
            select $"{Say(x.P)}: weeks {i} and {i + 1}");
    }

    [Fact]
    public void Race_pace_comes_before_the_taper_and_the_taper_s_hard_session_is_never_the_longest()
    {
        ShouldHold(
            from x in Fresh.Value
            let peak = x.Plan.Weeks.Where(w => w.Phase == TrainingPhase.Peak && !w.IsCutback).SelectMany(w => w.Sessions).ToList()
            let build = x.Plan.Weeks.Where(IsBuilding).SelectMany(w => w.Sessions).Where(s => ExpectedEffort.IsHard(s.Type)).Select(s => s.DistanceKm).ToList()
            let taper = x.Plan.Weeks.Where(w => w.Phase == TrainingPhase.Taper).SelectMany(w => w.Sessions).Where(s => ExpectedEffort.IsHard(s.Type)).Select(s => s.DistanceKm).ToList()
            let noRacePace = x.Plan.Weeks.Count(w => w.Phase == TrainingPhase.Peak && !w.IsCutback) >= 2 && !peak.Any(s => s.Type is SessionType.RacePace or SessionType.LongRunRacePace)
            // The smallest weeks have no room for a race-pace session at all.
            where noRacePace && x.Plan.Weeks.Where(w => w.Phase != TrainingPhase.RaceWeek).Max(w => w.PlannedKm) >= 40 || build.Count > 0 && taper.Count > 0 && taper.Max() > build.Max() + 1
            select $"{Say(x.P)}: {(noRacePace ? "no race pace in Peak" : $"taper {taper.Max()} over {build.Max()}")}");
    }

    [Theory]
    [InlineData(5, 20)]
    [InlineData(10, 42)]
    [InlineData(21.0975, 90)]
    [InlineData(42.195, 205)]
    [InlineData(56, 300)]
    [InlineData(90, 540)]
    public void Hard_asks_a_strong_runner_for_at_least_the_hard_running_of_the_version_before(double km, double minutes)
    {
        static double Work(TrainingPlan plan) => plan.Weeks.Where(IsBuilding).SelectMany(w => w.Sessions).Where(IsHard).Sum(s => s.Shape.WorkKm);
        ShouldHold(
            from runs in new[] { 5, 6, 7 }
            from weeklyKm in new[] { 55.0, 70, 85 }
            from weeks in new[] { 12, 16, 20 }
            from experience in new[] { Experience.Regular, Experience.Experienced }
            let p = Runner(km, minutes, weeks, runs, weeklyKm, TrainingLevel.Hard, experience: experience)
            let hard = Work(TrainingPlanGenerator.Generate(p))
            let older = Work(TrainingPlanGenerator.Generate(p with { GeneratorVersion = TrainingPlanGenerator.RacePaceLongRunsVersion }))
            // Hills count for nothing here, and an ultra plan has them where the version before repeated race pace.
            where hard < older * (km > 50 ? 0.75 : 0.95)
            select $"{Say(p)}, {weeks} weeks: {hard:0} km, {older:0} before ({hard / older:0%})");
    }

    [Fact]
    public void Easy_is_easier_than_medium_and_than_the_version_before_it()
    {
        ShouldHold(
            from race in Races
            from runs in new[] { 5, 6, 7 }
            from weeklyKm in new[] { 45.0, 60, 75 }
            from weeks in new[] { 12, 18 }
            let p = Runner(race.Km, race.Minutes, weeks, runs, weeklyKm, TrainingLevel.Easy)
            let easy = TotalKm(p)
            let medium = TotalKm(p with { Level = TrainingLevel.Medium })
            let older = TotalKm(p with { GeneratorVersion = TrainingPlanGenerator.RacePaceLongRunsVersion })
            where easy >= medium * 0.99 || easy > older
            select $"{Say(p)}, {weeks} weeks: {easy:0} km, medium {medium:0}, before {older:0}");

        static double TotalKm(PlanParameters p) => TrainingPlanGenerator.Generate(p).Weeks.Where(IsBuilding).Sum(w => w.PlannedKm);
    }

    [Fact]
    public void A_coach_s_long_run_format_is_safe_in_every_week()
    {
        foreach (var (km, minutes) in Races)
            foreach (var level in Levels)
            {
                var p = Runner(km, minutes, 14, 5, 45, level);
                foreach (var week in TrainingPlanGenerator.Generate(p).Weeks)
                    foreach (var format in Enum.GetValues<LongRunFormat>())
                    {
                        var plan = TrainingPlanGenerator.Generate(p with { Coaching = [CoachDecision.AsPlanned(week.StartDate, CoachVerdict.OnTrack, CoachReason.RanAsPlanned) with { LongRun = format }] });
                        plan.Weeks.Where(w => w.Phase == TrainingPhase.Taper).ShouldAllBe(w => LongRun(w).Type == SessionType.LongRun);
                    }
            }
    }

    [Fact]
    public void A_harder_level_part_way_through_asks_for_at_least_what_the_plan_did()
    {
        ShouldHold(
            from race in Races
            from runs in new[] { 4, 5, 6 }
            from weeklyKm in new[] { 25.0, 40, 55 }
            from week in new[] { 3, 6, 8 }
            from pair in new (TrainingLevel From, TrainingLevel To)[] { (TrainingLevel.Easy, TrainingLevel.Medium), (TrainingLevel.Easy, TrainingLevel.Hard), (TrainingLevel.Medium, TrainingLevel.Hard) }
            let before = Runner(race.Km, race.Minutes, 16, runs, weeklyKm, pair.From)
            let stayed = TrainingPlanGenerator.Generate(before).Weeks.Skip(week).Where(IsBuilding).ToList()
            let changed = TrainingPlanGenerator.Generate(SwitchedFrom(before, pair.To, week)).Weeks.Skip(week).Where(IsBuilding).ToList()
            where changed.Max(w => w.PlannedKm) < stayed.Max(w => w.PlannedKm) * 0.93 || changed.Sum(w => w.PlannedKm) < stayed.Sum(w => w.PlannedKm) * 0.96
            select $"{Say(before)} to {pair.To} in week {week + 1}: {changed.Max(w => w.PlannedKm)}, total {changed.Sum(w => w.PlannedKm)}, was {stayed.Max(w => w.PlannedKm)} and {stayed.Sum(w => w.PlannedKm)}");
    }

    [Fact]
    public void A_rebuild_soon_after_a_change_of_level_starts_from_what_the_runner_really_had()
    {
        ShouldHold(
            from race in Races
            from to in Levels
            from later in new[] { 0, 1, 2 }
            from setback in new[] { Setback.MissedTraining, Setback.Illness, Setback.Injury }
            let was = to == TrainingLevel.Easy ? TrainingLevel.Hard : TrainingLevel.Easy
            let p = SwitchedFrom(Runner(race.Km, race.Minutes, 16, 5, 45, was), to, 6)
            let changed = TrainingPlanGenerator.Generate(p)
            let had = changed.Weeks.Where(w => w.StartDate >= p.Switch!.From).Take(later).Select(w => w.PlannedKm).Append(p.Switch!.FromKm).Max()
            let share = setback switch { Setback.MissedTraining => 0.8, Setback.Illness => 0.6, _ => 0.5 }
            let rebuilt = TrainingPlanGenerator.Generate(p with { Replan = new(p.Switch!.From.AddDays(7 * later), setback) })
            let first = rebuilt.Weeks.First(w => w.StartDate >= p.Switch!.From.AddDays(7 * later))
            where first.PlannedKm > had * share * 1.1 + 0.5
            select $"{Say(p)} {setback} {later} weeks later: {first.PlannedKm} from {had}");
    }

    [Fact]
    public void A_change_of_level_never_hides_that_a_plan_is_thin()
    {
        var thin = Runner(42.195, 300, 14, 4, 20, TrainingLevel.Medium);
        foreach (var to in new[] { TrainingLevel.Easy, TrainingLevel.Hard })
        {
            var p = SwitchedFrom(thin, to, 4);
            var plan = TrainingPlanGenerator.Generate(p);

            plan.Warnings.ShouldContain(w => w.Code == "low-volume");
            TrainingPlanGenerator.AssessGoal(p, plan, p.Switch!.From).Verdict.ShouldBe(GoalVerdict.Stretch);
        }
    }

    [Fact]
    public void A_change_in_the_foundation_weeks_is_simply_a_plan_of_the_new_level()
    {
        var p = Runner(21.0975, 115, 26, 5, 30, TrainingLevel.Easy) with { StartOn = Today };
        var changed = TrainingPlanGenerator.Generate(p with { Level = TrainingLevel.Medium, Switch = new(Today.AddDays(14), 30, 10) });

        changed.Weeks.ShouldBeEquivalentTo(TrainingPlanGenerator.Generate(p with { Level = TrainingLevel.Medium }).Weeks);
    }

    [Fact]
    public void A_daily_runner_starts_from_their_usual_run_in_foundation_weeks_too()
    {
        var plan = TrainingPlanGenerator.Generate(Runner(56, 320, 26, 7, 70, TrainingLevel.Hard) with { StartOn = Today });

        plan.Weeks[0].Sessions.Where(s => s.Type == SessionType.Easy).ShouldAllBe(s => s.DistanceKm >= 10);
        plan.Weeks[0].PlannedKm.ShouldBeLessThanOrEqualTo(77);
    }

    [Fact]
    public void Goal_pace_in_long_runs_never_jumps_after_a_change_of_level()
    {
        ShouldHold(
            from minutes in new[] { 200.0, 239, 260, 290 }
            from weeks in new[] { 12, 14, 16, 18 }
            from week in new[] { 5, 7, 8, 9 }
            from to in new[] { TrainingLevel.Medium, TrainingLevel.Hard }
            let easy = Runner(42.195, minutes, weeks, 5, 45, TrainingLevel.Easy)
            let done = Blocks(TrainingPlanGenerator.Generate(easy).Weeks.Take(week)).DefaultIfEmpty().Max()
            let ahead = Blocks(TrainingPlanGenerator.Generate(SwitchedFrom(easy, to, week)).Weeks.Skip(week)).ToList()
            where ahead.Count > 0 && ahead[0] > Math.Max(6, done + 3)
            select $"{Say(easy)}, {weeks} weeks, to {to} in week {week + 1}: {ahead[0]} km after {done}");

        static IEnumerable<double> Blocks(IEnumerable<PlanWeek> weeks) => weeks.SelectMany(w => w.Sessions).Where(s => s.Type == SessionType.LongRunRacePace).Select(s => s.Shape.WorkKm);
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
        PlanEffort.Of(TrainingPlanGenerator.Generate(Runner(21.0975, 100, 14, 5, 55, TrainingLevel.Hard))).HardDays.ShouldBe(3);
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

    /// <summary>Realistic runners, each at every level: 5 km a run and more, up to daily runners with a big week behind them.</summary>
    private static readonly Lazy<(PlanParameters P, TrainingPlan[] Plans)[]> AtEveryLevel = new(() =>
        [.. (from race in Races
         from weeks in new[] { 8, 12, 16 }
         from runs in new[] { 3, 4, 5, 6, 7 }
         from perRun in new[] { 5.0, 7, 10, 12 }
         from experience in Enum.GetValues<Experience>()
         where perRun * runs <= 84 && !(experience == Experience.New && perRun * runs > 45)
         select Runner(race.Km, race.Minutes, weeks, runs, perRun * runs, TrainingLevel.Easy, experience: experience))
        .AsParallel().AsOrdered().Select(p => (p, Levels.Select(l => TrainingPlanGenerator.Generate(p with { Level = l })).ToArray()))]);

    [Fact]
    public void A_harder_level_is_never_clearly_smaller_than_the_one_below_it()
    {
        static (double Peak, double Total, double Longest, int Hard) Size(TrainingPlan plan)
        {
            var building = plan.Weeks.Where(IsBuilding).ToList();
            return (building.Max(w => w.PlannedKm), building.Sum(w => w.PlannedKm), building.Max(w => LongRun(w).DistanceKm), building.SelectMany(w => w.Sessions).Count(IsHard));
        }

        ShouldHold(
            from x in AtEveryLevel.Value
            from i in new[] { 1, 2 }
            let below = Size(x.Plans[i - 1])
            let level = Size(x.Plans[i])
            where level.Peak < below.Peak * 0.94 || level.Total < below.Total * 0.96 || level.Longest < below.Longest - 1.5 || level.Hard < below.Hard - 2
            select $"{Say(x.P)}, {x.Plans[i].Weeks.Count} weeks: {Levels[i]} {level} under {below}");
    }

    [Fact]
    public void Hard_running_stays_a_sensible_share_of_every_full_week() =>
        ShouldHold(
            from x in AtEveryLevel.Value
            from plan in x.Plans
            from week in FullWeeks(plan)
            let share = week.Sessions.Sum(s => s.Shape.WorkKm) / week.PlannedKm
            where share > 0.38
            select $"{Say(x.P)}: week {week.Number} is {share:0%} hard");

    [Fact]
    public void An_easy_run_stops_at_two_hours_and_at_an_hour_and_a_half_for_a_new_runner() =>
        ShouldHold(
            from x in Fresh.Value
            from s in x.Plan.Weeks.Where(IsBuilding).SelectMany(w => w.Sessions)
            where s.Type is SessionType.Easy or SessionType.EasyWithStrides or SessionType.Recovery && s.DistanceKm > 3
            let minutes = 60 * s.DistanceKm / x.Plan.Paces[PaceZone.Easy].Midpoint.KilometresIn(TimeSpan.FromHours(1))
            where minutes > (x.P.Experience == Experience.New ? 90 : 120) + 5
            select $"{Say(x.P)}: {s.DistanceKm} km easy is {minutes:0} minutes");

    [Fact]
    public void A_third_hard_day_takes_a_week_that_can_carry_it()
    {
        int MostHard(double weeklyKm) => TrainingPlanGenerator.Generate(Runner(21.0975, 120, 16, 5, weeklyKm, TrainingLevel.Hard)).Weeks.Max(w => w.Sessions.Count(IsHard));

        MostHard(25).ShouldBe(2);
        MostHard(50).ShouldBe(3);
    }

    [Fact]
    public void Hard_for_someone_easy_suits_is_said_but_still_theirs_to_choose()
    {
        TrainingPlan Of(double weeklyKm, TrainingLevel level) => TrainingPlanGenerator.Generate(Runner(21.0975, 120, 16, 5, weeklyKm, level));

        Of(25, TrainingLevel.Hard).Warnings.ShouldContain(w => w.Code == "hard-for-you" && w.Message.Contains("25 km"));
        Of(25, TrainingLevel.Medium).Warnings.ShouldNotContain(w => w.Code == "hard-for-you");
        Of(50, TrainingLevel.Hard).Warnings.ShouldNotContain(w => w.Code == "hard-for-you");
    }

    [Fact]
    public void An_easy_plan_s_warning_gives_the_week_it_really_builds_to()
    {
        var plan = TrainingPlanGenerator.Generate(Runner(56, 270, 20, 6, 90, TrainingLevel.Easy, experience: Experience.Experienced));

        plan.Warnings.Single(w => w.Code == "low-volume").Message.ShouldContain($"about {Math.Round(plan.Weeks.Where(IsBuilding).Max(w => w.PlannedKm))} km a week");
    }

    [Fact]
    public void Nobody_s_first_hard_session_is_in_the_taper() =>
        ShouldHold(
            from x in Fresh.Value.Append((P: Runner(42.195, 320, 16, 4, 15, TrainingLevel.Easy, experience: Experience.New),
                Plan: TrainingPlanGenerator.Generate(Runner(42.195, 320, 16, 4, 15, TrainingLevel.Easy, experience: Experience.New))))
            where !x.Plan.Weeks.Where(IsBuilding).SelectMany(w => w.Sessions).Any(IsHard)
            where x.Plan.Weeks.Where(w => w.Phase == TrainingPhase.Taper).SelectMany(w => w.Sessions).Any(IsHard)
            select Say(x.P));

    [Fact]
    public void After_time_away_weeks_grow_from_what_was_really_run()
    {
        ShouldHold(
            from race in Races.Skip(1).Take(4)
            from level in Levels
            from runner in new[] { (3, 25.0), (4, 35.0), (5, 25.0), (5, 45.0), (7, 70.0) }
            let p = Runner(race.Km, race.Minutes, 14, runner.Item1, runner.Item2, level)
            let written = TrainingPlanGenerator.Generate(p)
            from day in new[] { 27, 40, 59 }
            from rest in new[] { (3, BreakReason.Holiday), (11, BreakReason.Holiday), (11, BreakReason.Illness), (21, BreakReason.Injury) }
            let gone = Today.AddDays(day)
            // Away before training began: nothing to grow from.
            where written.Weeks[0].StartDate.AddDays(7) <= gone
            let plan = Away(written, gone, rest.Item1, rest.Item2)
            from week in plan.Weeks.Where(w => w.Phase != TrainingPhase.RaceWeek && w.StartDate >= gone.AddDays(rest.Item1))
            let earlier = plan.Weeks.Where(w => w.StartDate < week.StartDate).ToList()
            let most = earlier.Max(w => w.PlannedKm)
            let longest = earlier.Max(Longest)
            where week.PlannedKm > most * 1.1 + 0.5 || Longest(week) > longest + Math.Max(2, longest * 0.1) + 0.5 || Longest(week) > Math.Max(5, week.PlannedKm / 2) + 0.5
            select $"{Say(p)}, away {rest} from day {day}: week {week.Number} is {week.PlannedKm} with {Longest(week)} km, after {most} and {longest}");

        static double Longest(PlanWeek week) => week.Sessions.Where(s => WeeklyAssessments.IsLong(s.Type)).Select(s => s.DistanceKm).DefaultIfEmpty().Max();
    }

    [Theory]
    [InlineData(TrainingLevel.Easy, 24)]
    [InlineData(TrainingLevel.Medium, 26)]
    [InlineData(TrainingLevel.Hard, 26)]
    public void The_long_run_keeps_growing_after_an_early_holiday(TrainingLevel level, double atLeastKm)
    {
        var plan = Away(TrainingPlanGenerator.Generate(Runner(42.195, 255, 18, 5, 45, level)), Today.AddDays(24), 10, BreakReason.Holiday);

        plan.Weeks.Where(IsBuilding).Max(w => LongRunOrNone(w)).ShouldBeGreaterThanOrEqualTo(atLeastKm);

        static double LongRunOrNone(PlanWeek week) => week.Sessions.Where(s => WeeklyAssessments.IsLong(s.Type)).Select(s => s.DistanceKm).DefaultIfEmpty().Max();
    }

    [Fact]
    public void A_break_that_costs_the_build_says_so_with_the_plan_s_own_numbers()
    {
        var written = TrainingPlanGenerator.Generate(Runner(42.195, 255, 16, 5, 45, TrainingLevel.Medium));
        var laid = Away(written, Today.AddDays(59), 21, BreakReason.Injury);
        var plan = TrainingPlanGenerator.WarnedAfterBreaks(written, laid);

        plan.Warnings.ShouldNotContain(w => w.Code == "long-run-time-limit" || w.Code == "level-not-reached" || w.Code == "long-run-share");
        plan.Warnings.Single(w => w.Code == "break-cuts-build").Message.ShouldContain($"a biggest week of about {Math.Round(laid.Weeks.Where(w => IsBuilding(w) && w.StartDate >= Today.AddDays(80)).Max(w => w.PlannedKm))} km");
        TrainingPlanGenerator.WarnedAfterBreaks(written, written).ShouldBeSameAs(written);
    }

    [Fact]
    public void A_day_off_soon_after_a_break_costs_little_of_the_weeks_after_it() =>
        ShouldHold(
            from race in Races.Skip(1).Take(3)
            from level in Levels
            from runner in new[] { (3, 25.0), (5, 45.0), (7, 70.0) }
            let written = TrainingPlanGenerator.Generate(Runner(race.Km, race.Minutes, 14, runner.Item1, runner.Item2, level))
            from first in new[] { 5, 11, 21 }
            from later in new[] { 8, 11, 16, 23 }
            let gone = Today.AddDays(27)
            let one = Off(gone, first)
            let again = Off(one.Back.AddDays(later), 1)
            where written.Weeks[0].StartDate.AddDays(7) <= gone && again.Back < written.Weeks.Last(IsBuilding).StartDate.AddDays(-14)
            let without = TrainingBreaks.Apply(written, [one], growsFromReal: true)
            let with = TrainingBreaks.Apply(written, [one, again], growsFromReal: true)
            let most = without.Weeks.Where(IsBuilding).TakeLast(3).Max(w => w.PlannedKm)
            let left = with.Weeks.Where(IsBuilding).TakeLast(3).Max(w => w.PlannedKm)
            where left < most * 0.85
            select $"{race.Km} km {level} {runner}, {first} days off, then one {later} days later: {left} km, {most} without it");

    [Fact]
    public void An_easier_week_after_a_break_is_easier_than_the_ones_since() =>
        ShouldHold(
            from race in Races.Skip(1).Take(4)
            from level in Levels
            from runner in new[] { (4, 30.0), (5, 25.0), (5, 45.0), (7, 70.0) }
            from days in new[] { 5, 12, 21 }
            let gone = Today.AddDays(24)
            let written = TrainingPlanGenerator.Generate(Runner(race.Km, race.Minutes, 18, runner.Item1, runner.Item2, level))
            where written.Weeks[0].StartDate.AddDays(7) <= gone
            let plan = Away(written, gone, days, BreakReason.Holiday)
            from week in plan.Weeks.Where(w => w.IsCutback && w.StartDate >= gone.AddDays(days))
            let since = plan.Weeks.Where(w => w.StartDate >= gone.AddDays(days) && w.StartDate < week.StartDate).ToList()
            // Three kilometres is as short as a run gets.
            where since.Count > 0 && week.PlannedKm > since.Max(w => w.PlannedKm) * 0.9 && week.PlannedKm > runner.Item1 * 4 + 3
            select $"{race.Km} km {level} {runner}, {days} days off: week {week.Number} is {week.PlannedKm}, {since.Max(w => w.PlannedKm)} before");

    [Fact]
    public void What_a_break_costs_is_told_from_the_weeks_after_it()
    {
        var written = TrainingPlanGenerator.Generate(Runner(42.195, 255, 18, 5, 45, TrainingLevel.Medium));
        var back = Today.AddDays(93);
        var laid = TrainingBreaks.Apply(written, [Off(back.AddDays(-11), 11)], growsFromReal: true);
        var after = laid.Weeks.Where(w => IsBuilding(w) && w.StartDate >= back).ToList();
        after.ShouldNotBeEmpty();
        TrainingPlanGenerator.WarnedAfterBreaks(written, laid).Warnings.Single(w => w.Code == "break-cuts-build").Message
            .ShouldContain($"a biggest week of about {Math.Round(after.Max(w => w.PlannedKm))} km");

        var taper = written.Weeks.First(w => w.Phase == TrainingPhase.Taper).StartDate;
        var late = TrainingBreaks.Apply(written, [Off(taper.AddDays(-21), 21)], growsFromReal: true);
        TrainingPlanGenerator.WarnedAfterBreaks(written, late).Warnings.Single(w => w.Code == "break-cuts-build").Message.ShouldStartWith("There isn’t time to build again");
    }

    [Fact]
    public void A_day_off_just_before_the_taper_does_not_make_the_taper_bigger() =>
        ShouldHold(
            from race in Races.Skip(1).Take(3)
            from level in Levels
            from runner in new[] { (4, 35.0), (5, 45.0), (7, 70.0) }
            from days in new[] { 7, 12, 21 }
            let written = TrainingPlanGenerator.Generate(Runner(race.Km, race.Minutes, 16, runner.Item1, runner.Item2, level))
            let gone = Off(Today.AddDays(27), days)
            let taper = written.Weeks.First(w => !IsBuilding(w)).StartDate
            let laid = TrainingBreaks.Apply(written, [gone, Off(taper.AddDays(-5), 1)], growsFromReal: true)
            let most = laid.Weeks.Where(w => IsBuilding(w) && w.StartDate.AddDays(7) > gone.Back).Max(w => w.PlannedKm)
            let first = laid.Weeks.First(w => !IsBuilding(w)).PlannedKm
            where first > most
            select $"{race.Km} km {level} {runner}, {days} days off: the taper starts at {first}, after {most} at most");

    [Fact]
    public void A_second_break_before_a_whole_week_back_does_not_make_the_taper_bigger() =>
        ShouldHold(
            from race in Races.Skip(3).Take(2)
            from level in Levels
            from runner in new[] { (3, 25.0), (4, 35.0), (5, 45.0), (7, 70.0) }
            let written = TrainingPlanGenerator.Generate(Runner(race.Km, race.Minutes, 12, runner.Item1, runner.Item2, level))
            let gone = Off(Today.AddDays(24), 21)
            let laid = TrainingBreaks.Apply(written, [gone, Off(Today.AddDays(54), 3)], growsFromReal: true)
            let most = laid.Weeks.Where(w => IsBuilding(w) && w.StartDate.AddDays(7) > gone.Back).Max(w => w.PlannedKm)
            let taper = laid.Weeks.Where(w => w.Phase == TrainingPhase.Taper).Max(w => w.PlannedKm)
            where taper > most
            select $"{race.Km} km {level} {runner}: the taper reaches {taper}, after {most} at most");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_taper_after_two_breaks_is_judged_by_the_plan_it_belongs_to(bool rebuilt) =>
        ShouldHold(
            from race in Races.Skip(3).Take(2)
            from runner in new[] { (3, 25.0), (5, 45.0), (7, 70.0) }
            from back in new[] { 10, 12, 13 }
            let hard = Runner(race.Km, race.Minutes, 16, runner.Item1, runner.Item2, TrainingLevel.Hard)
            let change = Today.AddDays(56)
            let first = TrainingPlanGenerator.Generate(hard)
            // Smaller weeks from here on: rebuilt from less, or changed to an easier level.
            let next = TrainingPlanGenerator.Generate(rebuilt
                ? hard with { Replan = new PlanReplan(change, Setback.Behind, runner.Item2 * 0.6), ReplanGoal = hard.GoalTime }
                : hard with { Level = TrainingLevel.Easy })
            let written = next with { Weeks = [.. first.Weeks.Take(8), .. next.Weeks.Skip(8)] }
            let taper = written.Weeks.First(w => !IsBuilding(w))
            let gone = Off(taper.StartDate.AddDays(-back - 14), 14)
            let laid = TrainingBreaks.Apply(written, [gone, Off(gone.Back.AddDays(8), 1)], rebuilt ? change : null, growsFromReal: true, next)
            let most = laid.Weeks.Where(w => IsBuilding(w) && w.StartDate.AddDays(7) > gone.Back).Max(w => w.PlannedKm)
            let share = taper.PlannedKm / written.Weeks.Where(w => IsBuilding(w) && w.StartDate >= change).Max(w => w.PlannedKm)
            let asked = laid.Weeks[taper.Number - 1].PlannedKm
            where asked < most * share - 3
            select $"{race.Km} km {runner}, back {back} days before: the taper starts at {asked}, after {most}");

    [Theory]
    [InlineData(69, 65, 77, 3)] // A whole week back after the replan, before the second break.
    [InlineData(75, 69, 77, 1)] // The taper starts right after the replan.
    public void A_taper_rebuilt_midweek_between_two_breaks_is_not_cut_again(int replanned, int back, int again, int days)
    {
        var plan = Runner(21.0975, 115, 14, 5, 50, TrainingLevel.Hard);
        var from = Today.AddDays(replanned);
        var written = TrainingPlanGenerator.Generate(plan with { Replan = new PlanReplan(from, Setback.Behind, 30), ReplanGoal = plan.GoalTime });
        var laid = TrainingBreaks.Apply(written, [Off(Today.AddDays(back - 21), 21), Off(Today.AddDays(again), days)], from, growsFromReal: true);
        var last = Today.AddDays(again + days);
        written.Weeks.Count(w => !IsBuilding(w) && w.StartDate >= last).ShouldBeGreaterThan(0);
        foreach (var week in written.Weeks.Where(w => !IsBuilding(w) && w.StartDate >= last)) laid.Weeks[week.Number - 1].PlannedKm.ShouldBe(week.PlannedKm, 0.1, $"week {week.Number}");
    }

    [Fact]
    public void A_taper_comes_down_from_the_plans_biggest_week_even_when_a_known_holiday_made_the_last_ones_light()
    {
        var written = TrainingPlanGenerator.Generate(Runner(42.195, 239, 14, 5, 50, TrainingLevel.Hard));
        var taper = written.Weeks.First(w => !IsBuilding(w));
        var light = written with { Weeks = [.. written.Weeks.Select(w => IsBuilding(w) && w.StartDate >= taper.StartDate.AddDays(-28) ? w with { Sessions = [.. w.Sessions.Select(s => s with { DistanceKm = s.DistanceKm * 0.7 })] } : w)] };
        TrainingBreak[] breaks = [Off(taper.StartDate.AddDays(-24), 21), Off(taper.StartDate.AddDays(5), 1)];
        var laid = TrainingBreaks.Apply(light, breaks, growsFromReal: true);
        laid.Weeks[taper.Number].PlannedKm.ShouldBeLessThan(written.Weeks[taper.Number].PlannedKm * 0.6);
    }

    [Fact]
    public void Weeks_go_on_growing_when_runs_are_at_their_shortest()
    {
        var written = TrainingPlanGenerator.Generate(Runner(42.195, 300, 20, 3, 25, TrainingLevel.Easy));
        var first = Off(written.StartDate.AddDays(24), 27);
        var laid = TrainingBreaks.Apply(written, [first, Off(first.Back.AddDays(9), 2)], growsFromReal: true);
        var full = laid.Weeks.Where(w => IsBuilding(w) && !w.IsCutback && w.StartDate >= first.Back.AddDays(11)).ToList();
        full.Count.ShouldBeGreaterThan(3);
        for (var i = 2; i < full.Count; i++) full[i].PlannedKm.ShouldBeGreaterThan(full[i - 2].PlannedKm);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    public void An_injury_in_the_first_week_still_gets_a_gentle_way_back(int day)
    {
        var written = TrainingPlanGenerator.Generate(Runner(42.195, 255, 16, 4, 35, TrainingLevel.Medium));
        var rest = new TrainingBreak(Guid.NewGuid(), written.StartDate.AddDays(day), written.StartDate.AddDays(day + 28), BreakReason.Injury, BreakActivity.Rest);
        var laid = TrainingBreaks.Apply(written, [rest], growsFromReal: true);
        laid.Weeks.First(w => w.StartDate >= rest.Back).PlannedKm.ShouldBeLessThan(35 * 0.85);
    }

    private static TrainingBreak Off(DateOnly from, int days) => new(Guid.NewGuid(), from, from.AddDays(days), BreakReason.Holiday, BreakActivity.Rest);

    private static TrainingPlan Away(TrainingPlan plan, DateOnly from, int days, BreakReason reason) =>
        TrainingBreaks.Apply(plan, [new TrainingBreak(new Guid(1, 0, 0, new byte[8]), from, from.AddDays(days), reason, BreakActivity.Rest)], growsFromReal: true);
}
