using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Coaching;

/// <summary>Distance, long runs and durability: what the weekly coach may change for a runner, and what it never may.</summary>
public sealed class AdaptiveWeekTests
{
    private static readonly DateOnly Monday = new(2026, 11, 16);
    private static readonly Distance Marathon = Distance.FromKilometres(42.195);
    private static readonly TimeSpan Goal = TimeSpan.FromHours(4);

    private static PlannedSession Long(DateOnly date, double km, SessionType type = SessionType.LongRun) => new(date, type, "Long run", "", "", km, PaceZone.LongRun);
    private static PlannedSession Tempo(DateOnly date) => new(date, SessionType.Tempo, "Tempo", "", "", 10, PaceZone.Tempo);
    private static RunEvidence Ran(double km, int? effort = 4, double? drift = null, double? slower = null, CheckInStatus status = CheckInStatus.Done, int week = 1, SessionType type = SessionType.LongRun) =>
        new(Long(Monday.AddDays(-7 * week + 6), km, type), new(status, effort), null, null, drift, slower);

    private static CoachDecision Strong(int weeksAgo, int dose = 0, double? km = null, LongRunFormat? longRun = null) =>
        new(Monday.AddDays(-7 * weeksAgo), CoachVerdict.Thriving, false, dose, false, [CoachReason.FeltEasierThanPlanned], Goal: Goal, WeeklyKm: km, LongRun: longRun);

    private static WeeklyReviewFacts Facts(double lastKm, double thisKm, SessionType longRun = SessionType.LongRun, EnduranceStatus durability = EnduranceStatus.Building,
        DistanceCategory category = DistanceCategory.Marathon, double most = 90, RecoveryReadiness recovery = RecoveryReadiness.Ready, bool cutback = false,
        TrainingPhase phase = TrainingPhase.Build, DateOnly? race = null, double? ran = null, double? before = null) => new(
            new(5, Monday, phase, cutback, [Tempo(Monday.AddDays(2)), Long(Monday.AddDays(6), thisKm - 10, longRun)]),
            new(4, Monday.AddDays(-7), TrainingPhase.Build, false, [Tempo(Monday.AddDays(-5)), Long(Monday.AddDays(-1), lastKm - 10)]),
            recovery, Goal, Progress: new(category, race ?? new DateOnly(2027, 2, 21), most, durability, ran, before));

    private static readonly IReadOnlyList<RunEvidence> GoodWeek = [new(Tempo(Monday.AddDays(-5)), new(CheckInStatus.Done, 3)), Ran(20)];

    private static CoachDecision Thriving(WeeklyReviewFacts facts, params CoachDecision[] previous) =>
        WeeklyReview.Guide(Strong(0, dose: 1), GoodWeek, previous.Length > 0 ? previous : [Strong(2), Strong(1)], facts);

    [Fact]
    public void Three_strong_weeks_step_distance_up_by_five_percent_and_nothing_else()
    {
        var call = Thriving(Facts(40, 40));
        call.WeeklyKm.ShouldBe(42);
        call.DoseStep.ShouldBe(0);
        call.LongRun.ShouldBeNull();
        call.PaceFactor.ShouldBe(1);
        call.Reasons.ShouldContain(CoachReason.OneDemandAtATime);
    }

    [Fact]
    public void Each_strong_week_steps_up_something_different()
    {
        Thriving(Facts(40, 40), Strong(2), Strong(1, km: 40)).LongRun.ShouldBe(LongRunFormat.Progression);
        var workout = Thriving(Facts(40, 40, durability: EnduranceStatus.Unknown), Strong(2), Strong(1, km: 40));
        (workout.DoseStep, workout.WeeklyKm, workout.LongRun).ShouldBe((1, null, null));
    }

    [Fact]
    public void A_short_race_steps_up_the_hard_session_first() =>
        Thriving(Facts(40, 40, category: DistanceCategory.TenK)).DoseStep.ShouldBe(1);

    [Fact]
    public void A_week_already_growing_or_big_enough_gets_no_more_distance()
    {
        Thriving(Facts(40, 44)).WeeklyKm.ShouldBeNull();
        Thriving(Facts(40, 40, most: 40.5)).WeeklyKm.ShouldBeNull();
    }

    [Theory]
    [InlineData(RecoveryReadiness.Unwell, false, TrainingPhase.Build)]
    [InlineData(RecoveryReadiness.NotReported, false, TrainingPhase.Build)]
    [InlineData(RecoveryReadiness.Ready, true, TrainingPhase.Build)]
    [InlineData(RecoveryReadiness.Ready, false, TrainingPhase.Taper)]
    public void Nothing_steps_up_without_recovery_or_in_an_easier_week(RecoveryReadiness recovery, bool cutback, TrainingPhase phase)
    {
        var call = Thriving(Facts(40, 40, recovery: recovery, cutback: cutback, phase: phase));
        call.WeeklyKm.ShouldBeNull();
        call.DoseStep.ShouldBeLessThanOrEqualTo(0);
        call.LongRun.ShouldBeNull();
    }

    [Fact]
    public void A_tired_runner_or_a_week_that_was_too_much_gets_ten_percent_less()
    {
        Thriving(Facts(40, 42, recovery: RecoveryReadiness.Tired)).WeeklyKm.ShouldBe(36);
        CoachDecision TooMuch(WeeklyReviewFacts facts, params CoachReason[] why) =>
            WeeklyReview.Guide(new(Monday, CoachVerdict.Struggling, true, -1, false, why, Goal: Goal), GoodWeek, [Strong(1)], facts);
        TooMuch(Facts(40, 42), CoachReason.FeltHarderThanPlanned).WeeklyKm.ShouldBe(36);
        // A week cut short by life holds. A week already planned lighter isn't cut again.
        TooMuch(Facts(40, 42), CoachReason.MissedVolume).WeeklyKm.ShouldBeNull();
        TooMuch(Facts(40, 32, cutback: true), CoachReason.FeltHarderThanPlanned).WeeklyKm.ShouldBeNull();
    }

    private static CoachDecision Lighter(int weeksAgo) => CoachDecision.AsPlanned(Monday.AddDays(-7 * weeksAgo), CoachVerdict.OnTrack, CoachReason.LighterWeekDone);

    [Fact]
    public void A_planned_lighter_week_neither_counts_nor_breaks_the_row()
    {
        StrongWeeks.InARow([Strong(3), Strong(2), Lighter(1), Strong(0)]).ShouldBe(3);
        StrongWeeks.InARow([Strong(2), Lighter(1), Strong(0)]).ShouldBe(2);
        StrongWeeks.InARow([Strong(3), Strong(2), Strong(1), Lighter(0)]).ShouldBe(0);
        StrongWeeks.InARow([Strong(3), Strong(2), CoachDecision.AsPlanned(Monday.AddDays(-7), CoachVerdict.OnTrack), Strong(0)]).ShouldBe(1);
        StrongWeeks.InARow([Strong(3), Strong(2), Strong(0)]).ShouldBe(1);
        // What stepped up before the lighter week still waits its turn after it.
        Thriving(Facts(40, 40), Strong(3), Strong(2, km: 40), Lighter(1)).LongRun.ShouldBe(LongRunFormat.Progression);
    }

    [Fact]
    public void Only_a_complete_lighter_week_is_marked_as_one()
    {
        var easyWeek = Facts(40, 40) with { Reviewed = new(4, Monday.AddDays(-7), TrainingPhase.Build, true, [Long(Monday.AddDays(-1), 20)]) };
        var onTrack = CoachDecision.AsPlanned(Monday, CoachVerdict.OnTrack, CoachReason.RanAsPlanned);
        StrongWeeks.IsLighterWeek(WeeklyReview.Guide(onTrack, [Ran(20)], [], easyWeek)).ShouldBeTrue();
        StrongWeeks.IsLighterWeek(WeeklyReview.Guide(onTrack, [Ran(20, status: CheckInStatus.CutShort)], [], easyWeek)).ShouldBeFalse();
        StrongWeeks.IsLighterWeek(WeeklyReview.Guide(onTrack, [Ran(20)], [], Facts(40, 40))).ShouldBeFalse();
    }

    [Fact]
    public void Strong_weeks_with_a_gap_step_nothing_up() => Thriving(Facts(40, 40), Strong(3), Strong(1)).WeeklyKm.ShouldBeNull();

    private static CoachDecision Short(bool twice, double? ran = 22, double? before = 24)
    {
        var missed = new CoachDecision(Monday, CoachVerdict.Struggling, true, -1, twice, [CoachReason.MissedVolume]);
        return WeeklyReview.Guide(missed, GoodWeek, twice ? [missed with { WeekStart = Monday.AddDays(-7) }] : [], Facts(40, 42, ran: ran, before: before));
    }

    [Fact]
    public void Two_short_weeks_restart_the_build_from_what_was_run_but_one_does_not()
    {
        Short(twice: true).WeeklyKm.ShouldBe(23);
        Short(twice: false).WeeklyKm.ShouldBeNull();
        Short(twice: true, ran: null).WeeklyKm.ShouldBeNull();
    }

    [Fact]
    public void An_unknown_distance_never_counts_as_none()
    {
        WeeklyMileage.RanKm([Ran(10), new(Tempo(Monday), null)], []).ShouldBeNull();
        WeeklyMileage.RanKm([Ran(10)], [null]).ShouldBeNull();
        WeeklyMileage.RanKm([Ran(10), Ran(8, status: CheckInStatus.Skipped)], [3]).ShouldBe(13);
    }

    [Theory]
    [InlineData(SessionType.LongRunRacePace, EnduranceStatus.Unknown, null)]
    [InlineData(SessionType.LongRunRacePace, EnduranceStatus.Fading, LongRunFormat.Easy)]
    [InlineData(SessionType.LongRunRacePace, EnduranceStatus.Building, LongRunFormat.Progression)]
    [InlineData(SessionType.LongRunRacePace, EnduranceStatus.Durable, LongRunFormat.MarathonPaceBlocks)]
    [InlineData(SessionType.LongRunFastFinish, EnduranceStatus.Durable, LongRunFormat.MarathonPaceBlocks)]
    [InlineData(SessionType.LongRun, EnduranceStatus.Durable, null)]
    [InlineData(SessionType.LongRun, EnduranceStatus.Fading, null)]
    public void The_format_follows_how_long_runs_have_held_up(SessionType written, EnduranceStatus durability, LongRunFormat? expected) =>
        LongRunChoice.For(Long(Monday, 24, written), DistanceCategory.Marathon, 60, durability, easing: false, null).ShouldBe(expected);

    [Fact]
    public void All_five_formats_can_be_chosen()
    {
        LongRunFormat? For(SessionType written, EnduranceStatus durability, int days = 60, bool easing = false, LongRunFormat? last = null) =>
            LongRunChoice.For(Long(Monday, 24, written), DistanceCategory.Marathon, days, durability, easing, last);
        new[]
        {
            For(SessionType.LongRunRacePace, EnduranceStatus.Durable, easing: true),
            For(SessionType.LongRunRacePace, EnduranceStatus.Building),
            For(SessionType.LongRunRacePace, EnduranceStatus.Durable),
            For(SessionType.LongRunRacePace, EnduranceStatus.Durable, last: LongRunFormat.MarathonPaceBlocks),
            For(SessionType.LongRunFastFinish, EnduranceStatus.Durable, days: 21),
        }.ShouldBe([LongRunFormat.Easy, LongRunFormat.Progression, LongRunFormat.MarathonPaceBlocks, LongRunFormat.FastFinish, LongRunFormat.DressRehearsal]);
    }

    [Fact]
    public void Durable_needs_long_runs_that_were_long_and_held_up()
    {
        EnduranceStatus Read(params RunEvidence[] runs) => Durability.Read(Marathon, runs).Status;
        Read(Ran(26, week: 1), Ran(24, week: 2)).ShouldBe(EnduranceStatus.Durable);
        Read(Ran(26)).ShouldBe(EnduranceStatus.Unknown);
        Read(Ran(16, week: 1), Ran(15, week: 2)).ShouldBe(EnduranceStatus.Building);
        // A plain tick says the distance was run, not how it went.
        Read(Ran(26, effort: null, week: 1), Ran(24, effort: null, week: 2)).ShouldBe(EnduranceStatus.Building);
        // One bad day isn't fading; two of the last three is.
        Read(Ran(26, drift: 9, week: 1), Ran(24, week: 2), Ran(24, week: 3)).ShouldBe(EnduranceStatus.Building);
        Read(Ran(26, drift: 9, week: 1), Ran(24, slower: 8, week: 2), Ran(24, week: 3)).ShouldBe(EnduranceStatus.Fading);
        Read(Ran(26, status: CheckInStatus.CutShort, week: 1), Ran(24, effort: 9, week: 2)).ShouldBe(EnduranceStatus.Fading);
        // A planned fast finish moves pace and heart rate on purpose.
        Read(Ran(26, drift: 9, week: 1, type: SessionType.LongRunFastFinish), Ran(24, drift: 9, week: 2, type: SessionType.LongRunFastFinish)).ShouldBe(EnduranceStatus.Durable);
    }

    [Fact]
    public void A_timed_run_can_only_prove_a_runner_faster()
    {
        TimeSpan? Reported(double km, double minutes) => Fitness.FromReported(Distance.FromKilometres(21.0975), TimeSpan.FromHours(2), Monday, [new(Monday.AddDays(-3), km * 1000, TimeSpan.FromMinutes(minutes))]);
        Reported(10, 53).ShouldNotBeNull().ShouldBeLessThan(TimeSpan.FromHours(2));
        Reported(10, 70).ShouldBeNull();
        Reported(10, 20).ShouldBeNull();
        // A slip on the keyboard moves the estimate by 5% at most.
        Reported(10, 30).ShouldBe(TimeSpan.FromMinutes(114));
    }

    [Fact]
    public void A_nudge_keeps_its_pace_when_the_goal_moves()
    {
        var call = Strong(0) with { PaceFactor = 1.04 };
        call.FactorAgainst(Goal).ShouldBe(1.04);
        call.FactorAgainst(Goal * 1.04).ShouldBe(1);
        (call with { Goal = null }).FactorAgainst(Goal * 1.04).ShouldBe(1.04);
        // Never further than a nudge, however far the goal moved.
        call.FactorAgainst(Goal * 0.7).ShouldBe(Fitness.MaxPaceFactor);
    }
}
