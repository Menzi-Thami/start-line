using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Plans;

/// <summary>The coach's distance and long-run calls inside a whole plan: every training rule still holds around them.</summary>
public sealed class AdaptivePlanTests
{
    private static readonly DateOnly Start = new(2026, 10, 5);
    private static PlanParameters Plan(double km = 42.195, int days = 5, double weekly = 35, Experience experience = Experience.Regular, int version = 3, params CoachDecision[] calls) => new(
        Distance.FromKilometres(km), TimeSpan.FromHours(km > 30 ? 4 : 2), new DateOnly(2027, 2, 21), Start,
        [.. new[] { DayOfWeek.Sunday, DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Saturday, DayOfWeek.Wednesday, DayOfWeek.Friday }.Take(days)],
        DayOfWeek.Sunday, weekly, experience, Coaching: calls.Length == 0 ? null : calls, GeneratorVersion: version);

    private static CoachDecision Call(PlanWeek week, double? km = null, LongRunFormat? longRun = null, bool restart = false) =>
        new(week.StartDate, restart ? CoachVerdict.Struggling : CoachVerdict.Thriving, restart, restart ? -1 : 0, restart, [CoachReason.RanAsPlanned], WeeklyKm: km, LongRun: longRun);

    private static List<PlanWeek> Building(TrainingPlan plan) => [.. plan.Weeks.Where(w => w.Phase is TrainingPhase.Base or TrainingPhase.Build or TrainingPhase.Peak)];

    private static void NeverJumps(TrainingPlan plan, DateOnly from)
    {
        double? last = null;
        foreach (var week in plan.Weeks.Where(w => w.Phase != TrainingPhase.RaceWeek))
        {
            if (last is { } km && week.StartDate >= from) week.PlannedKm.ShouldBeLessThanOrEqualTo(Math.Max(km * 1.1, 20) + 0.05, $"week {week.Number}");
            if (!week.IsCutback) last = week.PlannedKm;
        }
    }

    [Theory]
    [InlineData(42.195, 5, 4)]
    [InlineData(42.195, 4, 4)]
    [InlineData(42.195, 5, 3)]
    [InlineData(42.195, 4, 3)]
    [InlineData(21.0975, 4, 3)]
    [InlineData(21.0975, 5, 2)]
    [InlineData(42.195, 5, 1)]
    public void A_step_up_lifts_the_build_within_ten_percent_and_leaves_the_past_alone(double km, int days, int version)
    {
        var written = TrainingPlanGenerator.Generate(Plan(km, days, version: version));
        var week = Building(written).Where(w => !w.IsCutback).Skip(6).First();
        var before = Building(written).Last(w => !w.IsCutback && w.StartDate < week.StartDate);
        var lifted = TrainingPlanGenerator.Generate(Plan(km, days, version: version, calls: Call(week, before.PlannedKm * 1.09)));

        lifted.Weeks.Where(w => w.StartDate < week.StartDate).Select(w => w.PlannedKm).ShouldBe(written.Weeks.Where(w => w.StartDate < week.StartDate).Select(w => w.PlannedKm));
        lifted.Weeks.Single(w => w.StartDate == week.StartDate).PlannedKm.ShouldBeGreaterThanOrEqualTo(week.PlannedKm - 0.5);
        Building(lifted).Max(w => w.PlannedKm).ShouldBeLessThanOrEqualTo(Math.Max(Building(written).Max(w => w.PlannedKm),
            TrainingPlanGenerator.UsualPeakKm(Distance.FromKilometres(km), days, Experience.Regular)) + 2);
        NeverJumps(lifted, week.StartDate);
        lifted.RaceDate.ShouldBe(written.RaceDate);
    }

    [Theory]
    [InlineData(42.195, 5)]
    [InlineData(21.0975, 4)]
    public void A_restart_builds_back_from_what_was_run_and_tapers_from_there(double km, int days)
    {
        var written = TrainingPlanGenerator.Generate(Plan(km, days));
        var week = Building(written)[^5];
        var restarted = TrainingPlanGenerator.Generate(Plan(km, days, calls: Call(week, 24, restart: true)));
        var from = restarted.Weeks.Where(w => w.StartDate >= week.StartDate && w.Phase != TrainingPhase.RaceWeek).ToList();

        from[0].PlannedKm.ShouldBeLessThanOrEqualTo(24.5);
        from[1].PlannedKm.ShouldBeLessThanOrEqualTo(24 * 1.1 + 0.05);
        NeverJumps(restarted, week.StartDate.AddDays(7));
        var peak = Building(restarted).Where(w => w.StartDate >= week.StartDate).Max(w => w.PlannedKm);
        restarted.Weeks.Where(w => w.Phase == TrainingPhase.Taper).ShouldAllBe(w => w.PlannedKm <= peak);
    }

    [Theory]
    [InlineData(LongRunFormat.Easy, SessionType.LongRun)]
    [InlineData(LongRunFormat.Progression, SessionType.LongRunFastFinish)]
    [InlineData(LongRunFormat.MarathonPaceBlocks, SessionType.LongRunRacePace)]
    [InlineData(LongRunFormat.FastFinish, SessionType.LongRunFastFinish)]
    [InlineData(LongRunFormat.DressRehearsal, SessionType.LongRunRacePace)]
    public void Every_format_keeps_the_distance_and_adds_up_with_a_pace_on_every_step(LongRunFormat format, SessionType type)
    {
        foreach (var (km, days, version) in new[] { (42.195, 5, 3), (42.195, 4, 3), (21.0975, 5, 3), (50, 5, 3), (42.195, 5, 4), (42.195, 4, 4) })
        {
            var written = TrainingPlanGenerator.Generate(Plan(km, days, version: version));
            foreach (var week in Building(written).Where(w => !w.IsCutback && LongRun(w).DistanceKm >= LongRunChoice.MinBlocksKm))
            {
                var run = LongRun(TrainingPlanGenerator.Generate(Plan(km, days, version: version, calls: Call(week, longRun: format))).Weeks.Single(w => w.StartDate == week.StartDate));
                run.Type.ShouldBe(type);
                run.DistanceKm.ShouldBe(LongRun(week).DistanceKm, 1.5);
                var steps = run.Steps.ShouldNotBeNull();
                steps.Sum(Km).ShouldBe(run.DistanceKm, 0.01);
                Flat(steps).ShouldAllBe(s => s.DistanceKm > 0 && s.Pace != null && s.Pace.Fastest.SecondsPerKilometre <= s.Pace.Slowest.SecondsPerKilometre);
            }
        }
    }

    [Fact]
    public void A_harder_long_run_on_four_days_takes_the_place_of_the_second_hard_session()
    {
        var written = TrainingPlanGenerator.Generate(Plan(days: 4));
        var week = Building(written).First(w => !w.IsCutback && w.Phase == TrainingPhase.Build && LongRun(w).DistanceKm >= 14);
        var stepped = TrainingPlanGenerator.Generate(Plan(days: 4, calls: Call(week, longRun: LongRunFormat.Progression))).Weeks.Single(w => w.StartDate == week.StartDate);
        stepped.Sessions.Count(s => ExpectedEffort.IsHard(s.Type)).ShouldBeLessThanOrEqualTo(1);
    }

    [Theory]
    [InlineData(Setback.Illness)]
    [InlineData(Setback.Injury)]
    [InlineData(Setback.Behind)]
    public void Taking_the_slower_goal_settles_it(Setback setback)
    {
        var p = Plan(weekly: 30) with { Replan = new PlanReplan(new DateOnly(2027, 1, 20), setback, setback == Setback.Behind ? 20 : null), ReplanGoal = TimeSpan.FromHours(4) };
        var first = TrainingPlanGenerator.Generate(p).SuggestedGoal.ShouldNotBeNull();
        first.ShouldBeGreaterThan(p.GoalTime);

        var agreed = TrainingPlanGenerator.Generate(p with { GoalTime = first });
        agreed.SuggestedGoal.ShouldBeNull();
        agreed.Warnings.ShouldNotContain(w => w.Code == "goal-at-risk");
        // The plan as it was before this was remembered: it would have asked again, for slower still.
        TrainingPlanGenerator.Generate(p with { GoalTime = first, ReplanGoal = null }).SuggestedGoal.ShouldNotBeNull().ShouldBeGreaterThan(first);
    }

    [Theory]
    [InlineData(EnduranceStatus.Unknown, false)]
    [InlineData(EnduranceStatus.Fading, false)]
    [InlineData(EnduranceStatus.Building, true)]
    [InlineData(EnduranceStatus.Durable, true)]
    public void Speed_alone_never_raises_a_marathon_goal(EnduranceStatus durability, bool offered)
    {
        var weeks = Building(TrainingPlanGenerator.Generate(Plan())).Skip(5).Take(3);
        var calls = weeks.Select(w => CoachDecision.AsPlanned(w.StartDate, CoachVerdict.Thriving) with { Fitness = TimeSpan.FromMinutes(225), Durability = durability }).ToArray();
        (TrainingPlanGenerator.Generate(Plan(calls: calls)).SuggestedGoal is not null).ShouldBe(offered);
    }

    [Fact]
    public void Three_strong_weeks_fit_around_every_lighter_week()
    {
        // A lighter week has nothing hard in it, so it can never be strong itself: it mustn't undo the weeks around it.
        foreach (var km in new[] { 5, 10, 21.0975, 42.195 })
        {
            foreach (var experience in Enum.GetValues<Experience>())
            {
                var weeks = Building(TrainingPlanGenerator.Generate(Plan(km, 4, experience: experience)));
                weeks.Where(w => w.IsCutback).ShouldAllBe(w => !w.Sessions.Any(s => ExpectedEffort.IsHard(s.Type)));
                var calls = weeks.Select(w => CoachDecision.AsPlanned(w.StartDate.AddDays(7), w.IsCutback ? CoachVerdict.OnTrack : CoachVerdict.Thriving,
                    w.IsCutback ? CoachReason.LighterWeekDone : CoachReason.FeltEasierThanPlanned)).ToList();
                Enumerable.Range(1, calls.Count).Count(n => StrongWeeks.Enough(calls.Take(n)) && n < weeks.Count && !weeks[n].IsCutback).ShouldBeGreaterThanOrEqualTo(2, $"{km} km, {experience}");
            }
        }
    }

    private static PlannedSession LongRun(PlanWeek week) => week.Sessions.Single(s => s.Type is SessionType.LongRun or SessionType.LongRunFastFinish or SessionType.LongRunRacePace);
    private static double Km(SessionStep step) => step.Block is { } block ? step.Times * block.Sum(Km) : step.DistanceKm ?? 0;
    private static IEnumerable<SessionStep> Flat(IEnumerable<SessionStep> steps) => steps.SelectMany(s => s.Block is { } block ? Flat(block) : [s]);
}
