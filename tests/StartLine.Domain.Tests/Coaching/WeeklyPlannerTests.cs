using Shouldly;
using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Coaching;

/// <summary>The synthetic acceptance cases in docs/private-coach-acceptance.json, against the real planner and rules.</summary>
public class WeeklyPlannerTests
{
    private static readonly DateOnly Monday = new(2027, 1, 11);
    private static readonly DateOnly Today = Monday.AddDays(-1);
    private static readonly DateOnly RaceDay = new(2027, 3, 21);

    private static readonly PrivatePrescription Paces = new(1, [], [
        new PrivatePace(PaceZone.Recovery, 400, 430), new PrivatePace(PaceZone.Easy, 370, 400), new PrivatePace(PaceZone.LongRun, 365, 395),
        new PrivatePace(PaceZone.Tempo, 320, 330), new PrivatePace(PaceZone.Interval, 290, 300), new PrivatePace(PaceZone.Race, 330, 335)]);

    private static PrivateSession Run(DateOnly date, SessionType type, double km, PaceZone zone, int rpe = 4, string title = "Run") =>
        new(Guid.NewGuid(), date, type, title, rpe, zone, [new PrivateStep(StepKind.Run, km, null, zone, 370, 400, "steady", 1, [])]);

    private static PrivateSession Gym(DateOnly date, GymClass gym) =>
        new(Guid.NewGuid(), date, SessionType.Strength, gym == GymClass.Lower ? "Lower body" : "Upper body", 6, null, [], Gym: gym, DurationMinutes: 40);

    private sealed record Week(PrivatePrescription Plan, PrivateSession Long, PrivateSession Easy, PrivateSession Quality, PrivateSession LegDay);

    /// <summary>A 48 km week by default: Tue intervals 10, Wed easy 8, Fri easy 6, Sun long 24, lower-body gym on Saturday.</summary>
    private static Week FortyEight(double longKm = 24, DateOnly? monday = null, IEnumerable<PrivateSession>? extra = null)
    {
        var m = monday ?? Monday;
        var quality = Run(m.AddDays(1), SessionType.Intervals, 10, PaceZone.Interval, 8, "Intervals");
        var easy = Run(m.AddDays(2), SessionType.Easy, 8, PaceZone.Easy);
        var friday = Run(m.AddDays(4), SessionType.Easy, 6, PaceZone.Easy);
        var longRun = Run(m.AddDays(6), SessionType.LongRun, longKm, PaceZone.LongRun, 4, "Long run");
        var legs = Gym(m.AddDays(5), GymClass.Lower);
        var race = Run(RaceDay, SessionType.Race, 42.195, PaceZone.Race, 9, "Race");
        return new Week(Paces with { Sessions = [quality, easy, friday, longRun, legs, Gym(m, GymClass.Upper), .. extra ?? [], race] }, longRun, easy, quality, legs);
    }

    private static PersonalRun Recorded(DateOnly date, double km, int firstHalfHr = 140, int secondHalfHr = 140)
    {
        var samples = new List<ActivitySample>();
        var seconds = (int)(km * 1000 / 3);
        for (var t = 0; t <= seconds; t += 5)
            samples.Add(new ActivitySample(TimeSpan.FromSeconds(t), t * 3.0, HeartRate: t < seconds / 2 ? firstHalfHr : secondHalfHr));
        return new PersonalRun(date, km, 100, samples);
    }

    private static List<PersonalRun> FourWeeks(double longKm = 24, int secondHalfHr = 140) =>
        [.. Enumerable.Range(1, 4).SelectMany(k => new[]
        {
            Recorded(Monday.AddDays(-7 * k + 1), 10), Recorded(Monday.AddDays(-7 * k + 2), 8),
            Recorded(Monday.AddDays(-7 * k + 4), 6), Recorded(Monday.AddDays(-7 * k + 6), longKm, 140, secondHalfHr),
        })];

    private static PersonalWeekReview Good(DateOnly week, TimeTrialResult? trial = null) =>
        new(week, PersonalVerdict.Progress, [], [], [], new PersonalSignals(48, 48, 4, 4, 400, 400, 1, 0, 0, 7.2, 360, 362),
            [new SessionOutcome(Guid.NewGuid(), week.AddDays(1), "Intervals", 10, 10, null, null, 24, 23)], CoachChange.None, trial);

    private static WeeklyEvidence Evidence(Week week, IReadOnlyList<PersonalRun>? runs = null, IReadOnlyList<PersonalFeedback>? feedback = null,
        IReadOnlyList<PersonalWeekReview>? reviews = null, DateOnly? forWeek = null, DateOnly? today = null) =>
        new(today ?? Today, forWeek ?? Monday, week.Plan, reviews ?? [Good(Monday.AddDays(-7)), Good(Monday.AddDays(-14))], runs ?? FourWeeks(),
            [.. Enumerable.Range(1, 28).Select(d => new PersonalRecovery(Monday.AddDays(-d), 50, true, 7.2))], feedback ?? [], new HashSet<DateOnly>(), 13800);

    private static (WeeklyProposal? Proposal, ProposalLimits Limits) Plan(WeeklyEvidence evidence)
    {
        var assessment = WeeklyAssessments.Assess(evidence);
        return (WeeklyPlanner.Propose(evidence, assessment, "stamp", evidence.Reviews.Count > 0 ? evidence.Reviews[0] : null), WeeklyPlanner.Limits(evidence, assessment));
    }

    [Fact]
    public void NewRecoveryFlagsBlockProgression()
    {
        var plan = FortyEight().Plan;
        var feedback = new PersonalFeedback(Today, 4, false, SessionType.LongRun);
        PersonalCoach.FeedbackBlocksProgression(plan, [feedback with { Cramps = true }]).ShouldBeTrue();
        PersonalCoach.FeedbackBlocksProgression(plan, [feedback with { Soreness = LegSoreness.Heavy }]).ShouldBeTrue();
    }

    [Fact]
    public void Coordinated_preview_grows_48_to_51_km_with_the_long_run_and_one_easy_km_and_lighter_legs()
    {
        var week = FortyEight();
        var (proposal, limits) = Plan(Evidence(week));

        proposal.ShouldNotBeNull();
        proposal.WeekKmBefore.ShouldBe(48);
        proposal.WeekKmAfter.ShouldBe(51);
        proposal.Edits.Single(e => e.SessionId == week.Long.Id).After.DistanceKm.ShouldBe(26);
        proposal.Edits.Single(e => e.SessionId == week.Easy.Id).After.DistanceKm.ShouldBe(9);
        var legs = proposal.Edits.Single(e => e.SessionId == week.LegDay.Id).After;
        legs.ReducedLoad.ShouldBeTrue();
        legs.DurationMinutes.ShouldBe(30);
        proposal.Edits.ShouldNotContain(e => e.SessionId == week.Quality.Id);

        var revised = WeeklyProposalRules.Apply(week.Plan, proposal, Today, new HashSet<DateOnly>(), limits);
        WeeklyPlanner.WeekKm(revised, Monday).ShouldBe(51);
        revised.Sessions.Single(s => s.Id == week.Quality.Id).ShouldBe(week.Quality);

        // Declining applies nothing: the plan is the plan it was.
        WeeklyPlanner.WeekKm(week.Plan, Monday).ShouldBe(48);
    }

    [Fact]
    public void A_test_pace_is_a_workout_not_a_new_goal()
    {
        var trial = new TimeTrialResult(10000, 2700, 47, 6000) { RaceKm = 42.195, PredictedRaceSeconds = 13220 };
        var week = FortyEight();
        var evidence = Evidence(week, reviews: [Good(Monday.AddDays(-7), trial), Good(Monday.AddDays(-14))]);
        var goal = WeeklyPlanner.Goal(evidence, WeeklyAssessments.Assess(evidence));

        goal.TestPaceSecondsPerKm.ShouldBe(313);
        goal.GoalSeconds.ShouldBe(13800);
        goal.EstimateFastSeconds.ShouldNotBeNull().ShouldBeLessThan(13220);
    }

    [Fact]
    public void An_unsafe_combined_increase_is_rejected_whole()
    {
        var week = FortyEight();
        var (proposal, limits) = Plan(Evidence(week));
        var harder = WeeklyOperations.AsLongRun(WeeklyOperations.WithDistance(week.Long, 26), LongRunFormat.MarathonPaceBlocks, week.Plan.Paces);
        var unsafeProposal = proposal! with
        {
            Edits = [.. proposal.Edits.Where(e => e.SessionId != week.Long.Id), new SessionEdit(week.Long.Id, week.Long, harder, "both")],
        };

        Should.Throw<DomainException>(() => WeeklyProposalRules.Apply(week.Plan, unsafeProposal, Today, new HashSet<DateOnly>(), limits));
    }

    [Fact]
    public void Unreachable_goal_surfaces_the_missing_qualifying_sessions()
    {
        var trial = Run(Monday.AddDays(3), SessionType.Tempo, 5, PaceZone.Race, 9, "5 km time trial");
        var week = FortyEight(22.5, extra: [trial]);
        var evidence = Evidence(week);
        var goal = WeeklyPlanner.Goal(evidence, WeeklyAssessments.Assess(evidence));

        goal.Gaps.ShouldContain(g => g.Contains("10 km time trial", StringComparison.Ordinal));
        goal.Gaps.ShouldContain(g => g.Contains("24 km long run", StringComparison.Ordinal));
        goal.GoalSeconds.ShouldBe(13800);
    }

    [Fact]
    public void A_historical_peak_is_never_the_starting_point()
    {
        var week = FortyEight(14);
        var evidence = Evidence(week, runs: FourWeeks(14)) with { HistoricalLongestKm = 34 };
        var assessment = WeeklyAssessments.Assess(evidence);
        var (proposal, limits) = Plan(evidence);

        assessment.Endurance.LongestRecentKm.ShouldBe(14);
        assessment.Endurance.Summary.ShouldContain("34 km");
        proposal.ShouldNotBeNull().Edits.Single(e => e.SessionId == week.Long.Id).After.DistanceKm.ShouldBe(16);
        var jump = proposal with
        {
            Edits = [new SessionEdit(week.Long.Id, week.Long, WeeklyOperations.WithDistance(week.Long, 20), "peak")],
            WeekKmAfter = proposal.WeekKmBefore + 6,
        };
        Should.Throw<DomainException>(() => WeeklyProposalRules.Apply(week.Plan, jump, Today, new HashSet<DateOnly>(), limits));
    }

    [Fact]
    public void Durability_holds_a_faster_goal_when_late_running_fades()
    {
        var trial = new TimeTrialResult(10000, 2700, 47, 6000) { RaceKm = 42.195, PredictedRaceSeconds = 13220 };
        var week = FortyEight();
        var evidence = Evidence(week, runs: FourWeeks(24, secondHalfHr: 160), reviews: [Good(Monday.AddDays(-7), trial), Good(Monday.AddDays(-14))]);
        var assessment = WeeklyAssessments.Assess(evidence);
        var goal = WeeklyPlanner.Goal(evidence, assessment);

        assessment.Endurance.Status.ShouldBe(EnduranceStatus.Fading);
        assessment.Endurance.Decoupling.ShouldNotBeNull().ShouldBeGreaterThan(WeeklyAssessments.DecouplingFading);
        goal.TestPaceSecondsPerKm.ShouldBeNull();
        goal.Gaps.ShouldContain(g => g.Contains("endurance", StringComparison.Ordinal));
        Plan(evidence).Proposal.ShouldBeNull();
    }

    [Fact]
    public void New_pain_withdraws_progression_and_a_stale_acceptance_changes_nothing()
    {
        var week = FortyEight();
        var (pending, _) = Plan(Evidence(week));
        var pain = Evidence(week, feedback: [new PersonalFeedback(Today, 5, Pain: true, SessionType.Easy)]);
        var (eased, limits) = Plan(pain);

        limits.NoIncrease.ShouldBeTrue();
        Should.Throw<DomainException>(() => WeeklyProposalRules.Apply(week.Plan, pending!, Today, new HashSet<DateOnly>(), limits));
        eased.ShouldNotBeNull().WeekKmAfter.ShouldBeLessThan(48);
        eased.Edits.Single(e => e.SessionId == week.Quality.Id).After.Type.ShouldBe(SessionType.Easy);

        // A plan edited after the proposal was made makes it stale.
        var edited = week.Plan with { Sessions = [.. week.Plan.Sessions.Select(s => s.Id == week.Easy.Id ? WeeklyOperations.WithDistance(s, 7) : s)] };
        Should.Throw<DomainException>(() => WeeklyProposalRules.Apply(edited, eased, Today, new HashSet<DateOnly>(), limits));
    }

    [Fact]
    public void Illness_stops_progression_and_soreness_or_cramps_hold_it()
    {
        var week = FortyEight();
        var ill = Plan(Evidence(week, feedback: [new PersonalFeedback(Today.AddDays(-2), 4, false, SessionType.Easy) { Ill = true }]));
        var sore = WeeklyAssessments.Assess(Evidence(week, feedback: [new PersonalFeedback(Today.AddDays(-1), 4, false, SessionType.Easy) { Soreness = LegSoreness.Heavy }]));
        var cramps = WeeklyAssessments.Assess(Evidence(week, feedback: [new PersonalFeedback(Today.AddDays(-1), 4, false, SessionType.LongRun) { Cramps = true }]));

        ill.Limits.NoIncrease.ShouldBeTrue();
        ill.Proposal.ShouldNotBeNull().Edits.Single(e => e.SessionId == week.Quality.Id).After.Type.ShouldBe(SessionType.Easy);
        sore.Recovery.Status.ShouldBe(RecoveryState.Strained);
        cramps.Recovery.Status.ShouldBe(RecoveryState.Strained);
        cramps.Recovery.Reasons.ShouldContain(r => r.Contains("isn't treated as a salt problem", StringComparison.Ordinal) || r.Contains("salt problem", StringComparison.Ordinal));
    }

    [Fact]
    public void Missing_data_shows_the_gap_and_never_increases()
    {
        var week = FortyEight();
        var evidence = Evidence(week, runs: []) with { Recovery = [] };
        var assessment = WeeklyAssessments.Assess(evidence);
        var (proposal, limits) = Plan(evidence);

        assessment.Coverage.ShouldContain(c => c.Contains("No watch runs", StringComparison.Ordinal));
        limits.RecentWeeklyKm.ShouldBeNull();
        proposal.ShouldBeNull();
        var (grow, _) = Plan(Evidence(week));
        Should.Throw<DomainException>(() => WeeklyProposalRules.Apply(week.Plan, grow!, Today, new HashSet<DateOnly>(), limits));
    }

    [Fact]
    public void Duplicate_recordings_count_once()
    {
        var run = Recorded(Monday.AddDays(-2), 10);
        WeeklyAssessments.Deduplicate([run, run with { Samples = [] }, Recorded(Monday.AddDays(-2), 5)]).Sum(r => r.Kilometres).ShouldBe(15);
    }

    [Fact]
    public void Fuel_units_are_hourly_and_drinks_count_once()
    {
        var intake = FuelIntake.Observe(new FuelLog(Today, 120, 80, 40, 1000, 500, null, true, false, null));

        intake.CarbsPerHour.ShouldBe(60);
        intake.FluidPerHour.ShouldBe(500);
        intake.SodiumPerHour.ShouldBe(250);
        intake.Tolerated.ShouldBe(true);
        FuelIntake.Observe(new FuelLog(Today, 60, null, null, null, null, null, null, null, null)).CarbsPerHour.ShouldBeNull();
        FuelIntake.Observe(new FuelLog(Today, 60, 0, null, null, null, null, null, null, null)).CarbsPerHour.ShouldBe(0);
    }

    [Fact]
    public void Unknown_sessions_and_non_finite_values_reject_the_whole_candidate()
    {
        var week = FortyEight();
        var (proposal, limits) = Plan(Evidence(week));
        var ghost = week.Long with { Id = Guid.NewGuid() };
        var unknown = proposal! with { Edits = [.. proposal.Edits, new SessionEdit(ghost.Id, ghost, ghost, "ghost")] };
        var nan = proposal with
        {
            Edits = [new SessionEdit(week.Easy.Id, week.Easy, week.Easy with { Steps = [week.Easy.Steps[0] with { DistanceKm = double.NaN }] }, "nan")],
        };
        var claimed = proposal with { WeekKmAfter = 49 };

        Should.Throw<DomainException>(() => WeeklyProposalRules.Apply(week.Plan, unknown, Today, new HashSet<DateOnly>(), limits));
        Should.Throw<DomainException>(() => WeeklyProposalRules.Apply(week.Plan, nan, Today, new HashSet<DateOnly>(), limits));
        Should.Throw<DomainException>(() => WeeklyProposalRules.Apply(week.Plan, claimed, Today, new HashSet<DateOnly>(), limits));
    }

    [Fact]
    public void Protected_logged_and_past_sessions_are_never_edited()
    {
        var week = FortyEight();
        var (proposal, limits) = Plan(Evidence(week));

        Should.Throw<DomainException>(() => WeeklyProposalRules.Apply(week.Plan, proposal!, Today, new HashSet<DateOnly> { week.Long.Date }, limits));
        Should.Throw<DomainException>(() => WeeklyProposalRules.Apply(week.Plan, proposal!, week.Long.Date, new HashSet<DateOnly>(), limits));
    }

    [Fact]
    public void Taper_keeps_the_plan_and_makes_up_nothing()
    {
        var taper = RaceDay.AddDays(-13).AddDays(-(int)RaceDay.AddDays(-13).DayOfWeek + 1);
        var week = FortyEight(monday: taper);
        var evidence = Evidence(week, forWeek: taper, today: taper.AddDays(-1));
        var (proposal, limits) = Plan(evidence);

        limits.NoIncrease.ShouldBeTrue();
        proposal.ShouldBeNull();
    }

    [Fact]
    public void Accept_is_one_revision_and_undo_restores_everything_unless_later_work_was_logged()
    {
        var week = FortyEight();
        var (proposal, limits) = Plan(Evidence(week));
        var revised = WeeklyProposalRules.Apply(week.Plan, proposal!, Today, new HashSet<DateOnly>(), limits);
        var saved = SavedPlan.CreatePrivate(Guid.NewGuid(), "Marathon", Inputs(), week.Plan);
        var now = new DateTimeOffset(2027, 1, 10, 20, 0, 0, TimeSpan.Zero);

        saved.ReviseByWeeklyPlan(revised, proposal!, Monday.AddDays(-7), now, "Next week", Today);
        Should.Throw<DomainException>(() => saved.ReviseByWeeklyPlan(revised, proposal!, Monday.AddDays(-7), now, "Again", Today));
        saved.PrescriptionChanges.Count.ShouldBe(1);
        WeeklyPlanner.WeekKm(saved.Prescription!, Monday).ShouldBe(51);

        Should.Throw<DomainException>(() => saved.UndoWeeklyPlan(Monday.AddDays(-7), Today, new HashSet<DateOnly> { week.Easy.Date }, now));
        WeeklyPlanner.WeekKm(saved.Prescription!, Monday).ShouldBe(51);

        saved.UndoWeeklyPlan(Monday.AddDays(-7), Today, new HashSet<DateOnly>(), now);
        WeeklyPlanner.WeekKm(saved.Prescription!, Monday).ShouldBe(48);
        saved.Prescription!.Sessions.Single(s => s.Id == week.LegDay.Id).ShouldBe(week.LegDay);
        saved.PrescriptionChanges.Single().UndoneAt.ShouldBe(now);
        Should.Throw<DomainException>(() => saved.UndoWeeklyPlan(Monday.AddDays(-7), Today, new HashSet<DateOnly>(), now));
    }

    [Fact]
    public void Gym_changes_stay_protected_outside_an_approved_recommendation()
    {
        var week = FortyEight();
        var lighter = week.Plan with { Sessions = [.. week.Plan.Sessions.Select(s => s.Id == week.LegDay.Id ? WeeklyOperations.ReduceLowerBody(s) : s)] };

        Should.Throw<DomainException>(() => PrescriptionRevision.EnsureOnlyFutureChanged(week.Plan, lighter, Today));
        PrescriptionRevision.EnsureOnlyFutureChanged(week.Plan, lighter, Today, new HashSet<Guid> { week.LegDay.Id });
        Should.Throw<DomainException>(() => PrescriptionRevision.EnsureOnlyFutureChanged(week.Plan, lighter, week.LegDay.Date, new HashSet<Guid> { week.LegDay.Id }));
    }

    [Theory]
    [InlineData(LongRunFormat.Easy, 26)]
    [InlineData(LongRunFormat.Progression, 26)]
    [InlineData(LongRunFormat.MarathonPaceBlocks, 26)]
    [InlineData(LongRunFormat.FastFinish, 26)]
    [InlineData(LongRunFormat.DressRehearsal, 30)]
    public void Every_long_run_format_keeps_its_total_and_pace_bands(LongRunFormat format, double km)
    {
        var shaped = WeeklyOperations.AsLongRun(Run(Monday.AddDays(6), SessionType.LongRun, km, PaceZone.LongRun), format, Paces.Paces);

        shaped.DistanceKm.ShouldBe(km);
        static IEnumerable<PrivateStep> Flat(IEnumerable<PrivateStep> steps) => steps.SelectMany(s => s.Kind == StepKind.Repeat ? Flat(s.Steps) : [s]);
        Flat(shaped.Steps).ShouldAllBe(s => s.FastestSecondsPerKm != null && s.SlowestSecondsPerKm != null);
    }

    private static SavedPlanInputs Inputs() =>
        new(null, "Synthetic marathon", 42.195, RaceDay, TimeSpan.FromSeconds(13800),
            [DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Friday, DayOfWeek.Sunday], DayOfWeek.Sunday, 48, Experience.Regular,
            [DayOfWeek.Monday, DayOfWeek.Saturday], Today);
}
