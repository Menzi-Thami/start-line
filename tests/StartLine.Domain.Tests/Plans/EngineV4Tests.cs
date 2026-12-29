using System.Text.Json;
using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Plans;

/// <summary>
/// What version 4 adds over version 3: a marathon's race-pace long runs, sized to the runner. One named rule each. Every older
/// rule still holds too (the V4 subclasses of the other generator tests), and version 3 itself is frozen
/// (<see cref="GeneratorFrozenSnapshotTests"/>).
/// </summary>
public sealed class EngineV4Tests
{
    private static readonly DateOnly Today = new(2026, 11, 2);

    private static readonly DayOfWeek[] ThreeDays = [DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Sunday];
    private static readonly DayOfWeek[] FourDays = [.. ThreeDays, DayOfWeek.Saturday];
    private static readonly DayOfWeek[] FiveDays = [.. FourDays, DayOfWeek.Wednesday];
    private static readonly DayOfWeek[] SixDays = [.. FiveDays, DayOfWeek.Monday];

    private static PlanParameters Marathon(string goal = "3:59:00", double currentKm = 40, Experience experience = Experience.Regular, DayOfWeek[]? days = null, int weeks = 20) => new(
        Distance.Marathon, TimeSpan.Parse(goal, System.Globalization.CultureInfo.InvariantCulture), Today.AddDays(7 * weeks - 1), Today, days ?? FiveDays, DayOfWeek.Sunday,
        currentKm, experience, GeneratorVersion: TrainingPlanGenerator.RacePaceLongRunsVersion);

    private static PlanParameters FirstTimer(string goal = "5:00:00") => Marathon(goal, 20, Experience.New, FourDays);

    private static PlannedSession LongRun(PlanWeek week) => week.Sessions.Single(s => WeeklyAssessments.IsLong(s.Type));

    private static List<PlanWeek> Training(TrainingPlan plan) =>
        [.. plan.Weeks.Where(w => w.Phase is TrainingPhase.Base or TrainingPhase.Build or TrainingPhase.Peak)];

    private static List<PlanWeek> WithBlocks(TrainingPlan plan) => [.. Training(plan).Where(w => LongRunChoice.IsSizedToTheRunner(LongRun(w)))];

    private static string Blocks(PlanWeek week)
    {
        var shape = LongRun(week).Shape;
        return $"{shape.WorkKm * 1000 / shape.RepMetres:0}x{shape.RepMetres / 1000:0}";
    }

    private static string[] Ladder(PlanParameters p) => [.. WithBlocks(TrainingPlanGenerator.Generate(p)).Select(Blocks)];

    [Theory]
    [InlineData("3:29:00", "2x3 2x4 3x4 3x5")]
    [InlineData("3:59:00", "2x2 2x3 3x3 3x4")]
    [InlineData("4:20:00", "2x2 2x2 3x2 3x3")]
    [InlineData("5:15:00", "2x1 2x1 2x2 3x2")]
    public void Race_pace_blocks_are_sized_to_the_goal_and_build_up_to_the_last_full_week(string goal, string ladder)
    {
        var plan = TrainingPlanGenerator.Generate(Marathon(goal, 45));

        string.Join(' ', WithBlocks(plan).Select(Blocks)).ShouldBe(ladder);
        WithBlocks(plan)[^1].ShouldBe(Training(plan)[^1]);
    }

    [Theory]
    [InlineData("5:00:00")]
    [InlineData("3:45:00")]
    public void A_first_timer_gets_the_gentle_blocks_whatever_the_goal(string goal) => Ladder(FirstTimer(goal)).ShouldBe(["2x1", "2x2", "3x2"]);

    [Theory]
    [InlineData("3:30:00", "3x5")]
    [InlineData("3:30:01", "3x4")]
    [InlineData("4:00:00", "3x4")]
    [InlineData("4:00:01", "3x3")]
    [InlineData("4:30:00", "3x3")]
    [InlineData("4:30:01", "3x2")]
    public void The_round_number_goals_belong_to_the_faster_side(string goal, string peak) => Ladder(Marathon(goal, 45))[^1].ShouldBe(peak);

    [Theory]
    [MemberData(nameof(Runners))]
    public void Race_pace_long_runs_always_have_an_easy_one_between_and_lighter_weeks_stay_easy(string goal, double km, Experience experience, int days, int weeks)
    {
        var plan = TrainingPlanGenerator.Generate(Runner(goal, km, experience, days, weeks));
        var longRuns = plan.Weeks.Where(w => w.Phase != TrainingPhase.RaceWeek).ToList();

        longRuns.Zip(longRuns.Skip(1)).ShouldAllBe(pair => LongRun(pair.First).Type == SessionType.LongRun || LongRun(pair.Second).Type == SessionType.LongRun);
        longRuns.Where(w => w.IsCutback || w.Phase is TrainingPhase.Base or TrainingPhase.Taper).ShouldAllBe(w => LongRun(w).Type == SessionType.LongRun);
        longRuns.ShouldNotContain(w => LongRun(w).Type == SessionType.LongRunFastFinish);
    }

    [Theory]
    [MemberData(nameof(Runners))]
    public void The_blocks_never_take_more_than_their_share_of_the_long_run_or_the_week(string goal, double km, Experience experience, int days, int weeks)
    {
        foreach (var week in WithBlocks(TrainingPlanGenerator.Generate(Runner(goal, km, experience, days, weeks))))
        {
            var run = LongRun(week);
            run.DistanceKm.ShouldBeGreaterThanOrEqualTo(LongRunChoice.MinBlocksKm);
            run.Shape.WorkKm.ShouldBeLessThanOrEqualTo(run.DistanceKm * 0.6, $"week {week.Number}");
            // The week is rounded to half kilometres after the blocks are chosen.
            run.Shape.WorkKm.ShouldBeLessThanOrEqualTo(week.PlannedKm * 0.25 + 0.5, $"week {week.Number}");
        }
    }

    [Theory]
    [MemberData(nameof(Runners))]
    public void A_week_with_race_pace_blocks_has_one_other_hard_session_and_no_more_race_pace(string goal, double km, Experience experience, int days, int weeks)
    {
        foreach (var week in WithBlocks(TrainingPlanGenerator.Generate(Runner(goal, km, experience, days, weeks))))
        {
            week.Sessions.Count(s => ExpectedEffort.IsHard(s.Type)).ShouldBeLessThanOrEqualTo(1, $"week {week.Number}");
            week.Sessions.ShouldNotContain(s => s.Type == SessionType.RacePace, $"week {week.Number}");
        }
    }

    [Theory]
    [MemberData(nameof(Runners))]
    public void Long_runs_are_as_long_as_they_were_in_version_3(string goal, double km, Experience experience, int days, int weeks)
    {
        var p = Runner(goal, km, experience, days, weeks);
        var before = TrainingPlanGenerator.Generate(p with { GeneratorVersion = TrainingPlanGenerator.SizedVersion });

        // The long run gives way only when a week can't fit 10% otherwise, which differs a little with the sessions around it.
        foreach (var (now, then) in TrainingPlanGenerator.Generate(p).Weeks.SkipLast(1).Zip(before.Weeks))
        {
            LongRun(now).DistanceKm.ShouldBe(LongRun(then).DistanceKm, 1, $"week {now.Number}");
        }
    }

    [Fact]
    public void A_runner_on_low_volume_gets_smaller_blocks_for_the_same_goal()
    {
        static double PeakWorkKm(double currentKm, DayOfWeek[] days) =>
            WithBlocks(TrainingPlanGenerator.Generate(Marathon("3:29:00", currentKm, days: days))).Max(w => LongRun(w).Shape.WorkKm);

        PeakWorkKm(45, FiveDays).ShouldBe(15);
        PeakWorkKm(20, ThreeDays).ShouldBeLessThan(12);
    }

    [Fact]
    public void A_build_too_short_for_the_whole_ladder_stops_short_of_the_top()
    {
        Ladder(Marathon(currentKm: 50, weeks: 16)).ShouldBe(["2x3", "3x3", "3x4"]);
        Ladder(Marathon(currentKm: 50, weeks: 12)).ShouldBe(["2x3", "3x3"]);
    }

    [Theory]
    [InlineData(5, 0.4)]
    [InlineData(10, 0.8)]
    [InlineData(21.0975, 1.8)]
    [InlineData(56, 6)]
    [InlineData(90, 10)]
    public void Every_other_distance_is_the_same_as_version_3(double km, double goalHours)
    {
        foreach (var days in new[] { ThreeDays, FourDays, FiveDays, SixDays })
        {
            var p = Marathon(days: days) with { RaceDistance = Distance.FromKilometres(km), GoalTime = TimeSpan.FromHours(goalHours) };

            JsonSerializer.Serialize(TrainingPlanGenerator.Generate(p))
                .ShouldBe(JsonSerializer.Serialize(TrainingPlanGenerator.Generate(p with { GeneratorVersion = TrainingPlanGenerator.SizedVersion })));
        }
    }

    [Fact]
    public void Blocks_sit_in_the_middle_of_an_easy_run_and_go_to_a_watch()
    {
        var run = LongRun(WithBlocks(TrainingPlanGenerator.Generate(Marathon()))[^1]);

        run.Detail.ShouldStartWith("4.5 km easy, then 3 × 4 km at goal pace with 1 km easy after each. Easy to finish.");
        var steps = run.Steps.ShouldNotBeNull();
        steps.Select(s => (s.Kind, s.DistanceKm, s.Times)).ShouldBe([(StepKind.Run, 4.5, 1), (StepKind.Repeat, null, 3), (StepKind.Run, 4.5, 1)]);
        steps[1].Block!.Select(s => (s.Zone, s.DistanceKm)).ShouldBe([(PaceZone.Race, 4.0), (PaceZone.LongRun, 1.0)]);
        StructuredWorkout.From(run).Workout.ShouldNotBeNull();
    }

    [Theory]
    [InlineData(RecoveryReadiness.Tired, EnduranceStatus.Durable)]
    [InlineData(RecoveryReadiness.Unwell, EnduranceStatus.Durable)]
    [InlineData(RecoveryReadiness.Ready, EnduranceStatus.Fading)]
    public void A_fatigued_runner_gets_an_easy_long_run_instead_of_the_blocks(RecoveryReadiness recovery, EnduranceStatus durability)
    {
        var p = Marathon();
        var plan = TrainingPlanGenerator.Generate(p);
        var week = WithBlocks(plan)[^1];

        var call = Reviewed(plan, week, recovery, durability);
        var eased = TrainingPlanGenerator.Generate(p with { Coaching = [call] }).Weeks.Single(w => w.StartDate == week.StartDate);

        LongRun(eased).Type.ShouldBe(SessionType.LongRun);
        LongRun(eased).Shape.ShouldBe(SessionStructure.Steady);
        eased.PlannedKm.ShouldBeLessThanOrEqualTo(week.PlannedKm);
    }

    [Theory]
    [InlineData(EnduranceStatus.Unknown)]
    [InlineData(EnduranceStatus.Building)]
    [InlineData(EnduranceStatus.Durable)]
    public void The_coach_leaves_blocks_the_plan_already_sized_as_they_are(EnduranceStatus durability)
    {
        var plan = TrainingPlanGenerator.Generate(Marathon());

        foreach (var week in WithBlocks(plan))
        {
            Reviewed(plan, week, RecoveryReadiness.Ready, durability).LongRun.ShouldBeNull($"week {week.Number}");
        }
    }

    [Fact]
    public void Asking_for_goal_pace_blocks_in_a_week_that_has_them_keeps_the_ones_sized_to_the_runner()
    {
        var p = FirstTimer();
        var week = WithBlocks(TrainingPlanGenerator.Generate(p))[^1];
        var call = CoachDecision.AsPlanned(week.StartDate, CoachVerdict.OnTrack) with { LongRun = LongRunFormat.MarathonPaceBlocks };

        Ladder(p with { Coaching = [call] }).ShouldBe(["2x1", "2x2", "3x2"]);
    }

    [Fact]
    public void A_step_the_coach_eased_comes_next_time_instead_of_being_jumped()
    {
        var p = Marathon();
        var weeks = WithBlocks(TrainingPlanGenerator.Generate(p));
        var eased = CoachDecision.AsPlanned(weeks[1].StartDate, CoachVerdict.OnTrack) with { LongRun = LongRunFormat.Easy };

        Ladder(p with { Coaching = [eased] }).ShouldBe(["2x2", "2x3", "3x3"]);
    }

    [Fact]
    public void A_strong_runner_isnt_offered_a_quicker_long_run_the_week_before_the_blocks()
    {
        var plan = TrainingPlanGenerator.Generate(Marathon());
        // Straight after a cutback, so last week's long run was easy too and nothing else holds this one back.
        var easy = Training(plan).Zip(Training(plan).Skip(1)).Last(pair => pair.First.IsCutback && LongRun(pair.Second).Type == SessionType.LongRun).Second;

        // The third strong week, after distance stepped up the week before: the long run would be next in line.
        CoachDecision Next(bool racePaceNext) => Reviewed(plan, easy, RecoveryReadiness.Ready, EnduranceStatus.Building, racePaceNext, strong: true);

        Next(racePaceNext: false).LongRun.ShouldBe(LongRunFormat.Progression);
        Next(racePaceNext: true).LongRun.ShouldBeNull();
    }

    [Fact]
    public void A_replan_starts_low_on_the_ladder_again_after_its_easy_weeks()
    {
        var p = Marathon();
        var from = WithBlocks(TrainingPlanGenerator.Generate(p))[1].StartDate;
        var rebuilt = TrainingPlanGenerator.Generate(p with { Replan = new PlanReplan(from, Setback.Injury) });
        var ahead = Training(rebuilt).Where(w => w.IsReplanned).ToList();

        ahead.Take(2).ShouldAllBe(w => LongRun(w).Type == SessionType.LongRun);
        var blocks = WithBlocks(rebuilt).Where(w => w.IsReplanned).ToList();
        blocks.ShouldNotBeEmpty();
        Blocks(blocks[0]).ShouldBeOneOf("2x2", "2x3");
        blocks.Select(w => LongRun(w).Shape.WorkKm).ShouldBeInOrder();
    }

    [Fact]
    public void A_format_chosen_for_the_older_plan_doesnt_carry_over_to_an_updated_marathon()
    {
        var call = CoachDecision.AsPlanned(Today, CoachVerdict.OnTrack) with { WeeklyKm = 40 };
        CoachDecision For(LongRunFormat format, DistanceCategory category) => LongRunChoice.ForUpdatedPlan(call with { LongRun = format }, category);

        For(LongRunFormat.Progression, DistanceCategory.Marathon).ShouldBe(call);
        For(LongRunFormat.Easy, DistanceCategory.Marathon).LongRun.ShouldBe(LongRunFormat.Easy);
        For(LongRunFormat.Progression, DistanceCategory.HalfMarathon).LongRun.ShouldBe(LongRunFormat.Progression);
    }

    [Theory]
    [InlineData(6, 0, true)]
    [InlineData(9, 0, false)]
    [InlineData(12, 9, true)]
    [InlineData(15, 9, false)]
    [InlineData(15, 12, true)]
    public void A_late_upgrade_needs_recent_work(double next, double done, bool allowed) =>
        LongRunChoice.CanEnterBlocks(next, done).ShouldBe(allowed);

    [Fact]
    public void Only_a_race_pace_long_run_finished_well_counts_towards_a_late_update()
    {
        var run = TrainingPlanGenerator.Generate(Marathon() with { GeneratorVersion = TrainingPlanGenerator.SizedVersion })
            .Weeks.SelectMany(w => w.Sessions).Last(s => s.Type == SessionType.LongRunRacePace);
        var well = new CheckInAnswers(CheckInStatus.Done, 6);
        double Counted(CheckInAnswers? said, double? recordedKm = null) => LongRunChoice.FinishedRacePaceKm([new RunEvidence(run, said, recordedKm)]);

        // The usual rating: done, and how it felt. No distance means the planned one.
        Counted(well).ShouldBe(run.Shape.WorkKm);
        Counted(well with { DistanceKm = run.DistanceKm * 0.96 }).ShouldBe(run.Shape.WorkKm);
        Counted(well with { DistanceUnreported = true }, run.DistanceKm).ShouldBe(run.Shape.WorkKm);

        Counted(null, run.DistanceKm).ShouldBe(0);
        Counted(well with { Effort = null }).ShouldBe(0);
        Counted(well with { Effort = 9 }).ShouldBe(0);
        Counted(well with { DistanceKm = run.DistanceKm * 0.9 }).ShouldBe(0);
        Counted(well, run.DistanceKm * 0.9).ShouldBe(0);
        Counted(well with { DistanceUnreported = true }).ShouldBe(0);
        Counted(well with { Pain = PainLevel.Niggle }).ShouldBe(0);
        Counted(well with { Ill = true }).ShouldBe(0);
        Counted(well with { Cramps = true }).ShouldBe(0);
        Counted(well with { ActualSessionType = SessionType.LongRun }).ShouldBe(0);
        Counted(well with { Status = CheckInStatus.CutShort }).ShouldBe(0);
    }

    [Fact]
    public void Slower_fitness_lowers_the_blocks_until_a_newer_call_says_otherwise()
    {
        var p = Marathon("3:29:00", 45);
        var weeks = WithBlocks(TrainingPlanGenerator.Generate(p));
        var slower = CoachDecision.AsPlanned(weeks[1].StartDate, CoachVerdict.OnTrack) with { Fitness = TimeSpan.FromHours(4.2) };
        var recovered = CoachDecision.AsPlanned(weeks[3].StartDate, CoachVerdict.OnTrack) with { Fitness = TimeSpan.FromHours(3.4) };

        // Read once, it still counts two and four weeks later: nobody has shown anything new.
        Ladder(p with { Coaching = [slower] }).ShouldBe(["2x3", "3x2", "3x3", "3x3"]);
        Ladder(p with { Coaching = [slower, recovered] }).ShouldBe(["2x3", "3x2", "3x3", "3x5"]);
    }

    [Fact]
    public void Fitness_ahead_of_the_goal_never_makes_the_blocks_bigger()
    {
        var p = Marathon("4:20:00", 45);
        var quick = CoachDecision.AsPlanned(Today.AddDays(7), CoachVerdict.OnTrack) with { Fitness = TimeSpan.FromHours(3.3) };

        Ladder(p with { Coaching = [quick] }).ShouldBe(Ladder(p));
    }

    private static string[] Midweek(TrainingPlan plan) => [.. Training(plan).SelectMany(w => w.Sessions).Where(s => s.Type == SessionType.RacePace)
        .Select(s => s.Shape.RepMetres is { } metres and > 0 && metres < s.Shape.WorkKm * 1000 ? $"{s.Shape.WorkKm * 1000 / metres:0}x{metres / 1000:0}" : $"{s.Shape.WorkKm:0}")];

    [Theory]
    [InlineData("3:29:00", 45, 55, 65)]
    [InlineData("3:59:00", 40, 50, 60)]
    [InlineData("3:59:00", 34, 50, 60)]
    public void Five_day_marathoners_practise_goal_pace_early_and_build_it_up(string goal, double km, double low, double high)
    {
        var plan = TrainingPlanGenerator.Generate(Marathon(goal, km));

        string.Join(' ', Midweek(plan)).ShouldBe("3x1 2x2 3x2 8");
        Training(plan).Take(4).SelectMany(w => w.Sessions).ShouldContain(s => s.Type == SessionType.RacePace);
        Training(plan).SelectMany(w => w.Sessions).Where(s => s.Type is SessionType.RacePace or SessionType.LongRunRacePace).Sum(s => s.Shape.WorkKm)
            .ShouldBeInRange(low, high);
    }

    [Theory]
    [MemberData(nameof(Runners))]
    public void Early_practice_is_only_for_regular_runners_on_five_days_in_a_week_big_enough(string goal, double km, Experience experience, int days, int weeks)
    {
        var early = Training(TrainingPlanGenerator.Generate(Runner(goal, km, experience, days, weeks)))
            .Where(w => w.Phase is TrainingPhase.Base or TrainingPhase.Build && w.Sessions.Any(s => s.Type == SessionType.RacePace)).ToList();

        if (days < 5 || experience == Experience.New) early.ShouldBeEmpty();
        // The week is rounded, and may come in a little under its target.
        early.ShouldAllBe(w => w.PlannedKm >= 34 && !w.IsCutback && LongRun(w).Type == SessionType.LongRun);
    }

    [Fact]
    public void Practice_replaces_a_progression_run_and_never_the_tempo()
    {
        var types = Training(TrainingPlanGenerator.Generate(Marathon())).SelectMany(w => w.Sessions).Select(s => s.Type).ToHashSet();

        types.ShouldContain(SessionType.Tempo);
        types.ShouldContain(SessionType.CruiseIntervals);
        types.ShouldNotContain(SessionType.ProgressionRun);
    }

    [Theory]
    [InlineData(true, EnduranceStatus.Durable)]
    [InlineData(false, EnduranceStatus.Fading)]
    public void A_held_week_or_fading_long_runs_skip_the_practice(bool hold, EnduranceStatus durability)
    {
        var p = Marathon();
        var week = Training(TrainingPlanGenerator.Generate(p)).First(w => w.Sessions.Any(s => s.Type == SessionType.RacePace));
        var call = CoachDecision.AsPlanned(week.StartDate, CoachVerdict.OnTrack) with { HoldVolume = hold, Durability = durability };

        TrainingPlanGenerator.Generate(p with { Coaching = [call] }).Weeks.Single(w => w.StartDate == week.StartDate)
            .Sessions.ShouldNotContain(s => s.Type == SessionType.RacePace);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(12)]
    [InlineData(16)]
    [InlineData(20)]
    [InlineData(24)]
    public void Builds_of_8_to_24_weeks_on_3_to_7_days_keep_their_distance_and_their_easy_weeks(int weeks)
    {
        foreach (var days in new[] { ThreeDays, FourDays, FiveDays, SixDays, Enum.GetValues<DayOfWeek>() })
        {
            var p = Marathon(days: days, weeks: weeks);
            var before = Training(TrainingPlanGenerator.Generate(p with { GeneratorVersion = TrainingPlanGenerator.SizedVersion }));
            var after = Training(TrainingPlanGenerator.Generate(p));
            after.Count.ShouldBe(before.Count);
            after.Sum(w => w.PlannedKm).ShouldBe(before.Sum(w => w.PlannedKm), before.Sum(w => w.PlannedKm) * 0.03);
            after.ShouldAllBe(w => w.Sessions.Count(s => ExpectedEffort.IsHard(s.Type)) <= 3);
            foreach (var (week, old) in after.Zip(before))
            {
                week.StartDate.ShouldBe(old.StartDate);
                if (week.IsCutback || LongRunChoice.IsSizedToTheRunner(LongRun(week)))
                    week.Sessions.ShouldNotContain(s => s.Type == SessionType.RacePace);
                if (days.Length < 5 && week.Phase == TrainingPhase.Base)
                    week.Sessions.ShouldNotContain(s => s.Type == SessionType.RacePace);
            }
        }
    }

    /// <summary>Runners from one end of the scale to the other: goal, weekly km now, experience, days a week and weeks to go.</summary>
    public static TheoryData<string, double, Experience, int, int> Runners()
    {
        var data = new TheoryData<string, double, Experience, int, int>();
        foreach (var (goal, km) in new[] { ("2:55:00", 70.0), ("3:29:00", 45), ("3:59:00", 40), ("4:25:00", 30), ("5:00:00", 20), ("6:00:00", 20) })
        {
            foreach (var experience in new[] { Experience.New, Experience.Regular, Experience.Experienced })
            {
                foreach (var days in new[] { 3, 4, 5, 6 })
                {
                    data.Add(goal, km, experience, days, days % 2 == 0 ? 20 : 14);
                }
            }
        }

        return data;
    }

    private static PlanParameters Runner(string goal, double km, Experience experience, int days, int weeks) =>
        Marathon(goal, km, experience, days switch { 3 => ThreeDays, 4 => FourDays, 5 => FiveDays, _ => SixDays }, weeks);

    /// <summary>The coach's call for a week, after one run just as planned (or, when strong, the third easier than planned).</summary>
    private static CoachDecision Reviewed(
        TrainingPlan plan, PlanWeek week, RecoveryReadiness recovery, EnduranceStatus durability, bool racePaceNext = false, bool strong = false)
    {
        var last = plan.Weeks.Single(w => w.StartDate == week.StartDate.AddDays(-7));
        var evidence = last.Sessions.Select(s => new RunEvidence(s, new CheckInAnswers(CheckInStatus.Done, ExpectedEffort.For(s.Type)!.Value.Low))).ToList();
        CoachDecision Strong(int weeksAgo, double? km = null) => new(week.StartDate.AddDays(-7 * weeksAgo), CoachVerdict.Thriving, false, 0, false, [CoachReason.FeltEasierThanPlanned], Goal: plan.GoalTime, WeeklyKm: km);
        var candidate = strong ? Strong(0) with { DoseStep = 1 } : CoachDecision.AsPlanned(week.StartDate, CoachVerdict.OnTrack, CoachReason.RanAsPlanned);

        // The week before is as big as this one, so growing distance isn't what decides.
        var reviewed = strong ? week with { StartDate = last.StartDate } : last;
        return WeeklyReview.Guide(candidate, evidence, strong ? [Strong(2), Strong(1, km: 60)] : [], new WeeklyReviewFacts(week, reviewed, recovery, plan.GoalTime,
            Progress: new ProgressFacts(plan.Category, plan.RaceDate, 200, durability, RacePaceNext: racePaceNext)));
    }
}
