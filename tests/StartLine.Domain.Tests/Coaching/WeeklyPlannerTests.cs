using Shouldly;
using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Coaching;

/// <summary>The synthetic acceptance cases in docs/private-coach-acceptance.json, against the real planner and rules.</summary>
public partial class WeeklyPlannerTests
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

    /// <summary>
    /// A 48 km week by default: Tue intervals 10, Wed easy 8, Fri easy 6, Sun long 24, lower-body gym on Saturday. With
    /// <paramref name="benchmarks"/> the plan already holds both qualifying sessions later on, so nothing needs scheduling.
    /// </summary>
    private static Week FortyEight(double longKm = 24, DateOnly? monday = null, IEnumerable<PrivateSession>? extra = null, bool benchmarks = true, double qualityKm = 10)
    {
        var m = monday ?? Monday;
        var quality = Run(m.AddDays(1), SessionType.Intervals, qualityKm, PaceZone.Interval, 8, "Intervals");
        PrivateSession[] later = benchmarks
            ?
            [
                new(Guid.NewGuid(), Monday.AddDays(17), SessionType.Tempo, "Thursday benchmark", 9, PaceZone.Race,
                    [new PrivateStep(StepKind.Run, 10, null, PaceZone.Race, 300, 310, "10 km effort", 1, [])], TimeTrial: true),
                new(Guid.NewGuid(), Monday.AddDays(27), SessionType.LongRunRacePace, "Long run at marathon pace", 6, PaceZone.LongRun,
                    [new PrivateStep(StepKind.Run, 14, null, PaceZone.LongRun, 365, 395, "easy", 1, []), new PrivateStep(StepKind.Run, 12, null, PaceZone.Race, 330, 335, "marathon pace", 1, [])]),
            ]
            : [];
        var easy = Run(m.AddDays(2), SessionType.Easy, 8, PaceZone.Easy);
        var friday = Run(m.AddDays(4), SessionType.Easy, 6, PaceZone.Easy);
        var longRun = Run(m.AddDays(6), SessionType.LongRun, longKm, PaceZone.LongRun, 4, "Long run");
        var legs = Gym(m.AddDays(5), GymClass.Lower);
        var race = Run(RaceDay, SessionType.Race, 42.195, PaceZone.Race, 9, "Race");
        return new Week(Paces with { Sessions = [quality, easy, friday, longRun, legs, Gym(m, GymClass.Upper), .. later, .. extra ?? [], race] }, longRun, easy, quality, legs);
    }

    private static PersonalRun Recorded(DateOnly date, double km, int firstHalfHr = 140, int secondHalfHr = 140)
    {
        var samples = new List<ActivitySample>();
        var seconds = (int)(km * 1000 / 2.6);   // 6:25/km: easy on this plan
        for (var t = 0; t <= seconds; t += 5)
            samples.Add(new ActivitySample(TimeSpan.FromSeconds(t), t * 2.6, HeartRate: t < seconds / 2 ? firstHalfHr : secondHalfHr));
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
    public void Measured_misses_need_distinct_weeks_and_recovery_takes_priority()
    {
        var evidence = Repeated(true);
        TrainingLimiter Read(WeeklyEvidence input) => PrivateWeekFocus.Limiter(input, WeeklyAssessments.Assess(input));
        Read(evidence).ShouldBe(TrainingLimiter.Speed);
        Read(evidence with { Reviews = [evidence.Reviews[0], evidence.Reviews[0]] }).ShouldBe(TrainingLimiter.Unclear);
        Read(evidence with { PastSessions = [.. evidence.Written.Select(s => s with { Type = SessionType.Tempo })] }).ShouldBe(TrainingLimiter.Threshold);
        Read(evidence with { Feedback = [new PersonalFeedback(Today, 5, true)] }).ShouldBe(TrainingLimiter.Recovery);
    }

    [Fact]
    public void Rising_completed_distance_proposes_recovery_without_compounding_a_written_cutback()
    {
        var week = FortyEight();
        var reviews = Enumerable.Range(1, 3).Select(i =>
        {
            var review = Good(Monday.AddDays(-7 * i));
            return review with { Signals = review.Signals with { DoneKm = 50 - (2 * i) } };
        }).ToList();
        var evidence = Evidence(week, reviews: reviews);
        var (proposal, limits) = Plan(evidence);
        limits.NoIncrease.ShouldBeTrue();
        var lighter = proposal.ShouldNotBeNull();
        lighter.WeekKmAfter.ShouldBeLessThan(lighter.WeekKmBefore);
        WeeklyProposalRules.Apply(week.Plan, lighter, Today, evidence.ProtectedDates, limits, evidence.Gym).Sessions
            .Single(s => s.Id == week.LegDay.Id).ReducedLoad.ShouldBeTrue();   // a recovery week is lighter in the gym too
        Plan(evidence with { PlannedCutback = true }).Proposal.ShouldBeNull();
        PrivateWeekFocus.Phase(evidence with { ForWeek = RaceDay.AddDays(-14) }, WeeklyAssessments.Assess(evidence)).ShouldBe(PrivatePhase.Taper);
        PrivateWeekFocus.Phase(evidence with { ForWeek = RaceDay.AddDays(-6) }, WeeklyAssessments.Assess(evidence)).ShouldBe(PrivatePhase.Race);
    }

    [Fact]
    public void Heavy_legs_protect_quality_but_upper_body_and_reduced_load_do_not()
    {
        var week = FortyEight();
        var evidence = Evidence(week);
        WeeklyEvidence WithGym(PrivateSession gym) => evidence with
        {
            Plan = week.Plan with { Sessions = [.. week.Plan.Sessions.Where(s => s.Date != Monday), gym] }
        };
        var legs = Gym(Monday, GymClass.Lower) with { TargetRpe = 8 };
        var input = WithGym(legs);
        var (proposal, limits) = Plan(input);
        limits.NoIncrease.ShouldBeTrue();
        // The leg day gives way and the run stays as written.
        var change = proposal.ShouldNotBeNull();
        change.Edits.Single().SessionId.ShouldBe(legs.Id);
        WeeklyProposalRules.Apply(input.Plan, change, Today, input.ProtectedDates, limits, input.Gym).Sessions.ShouldContain(week.Quality);
        Plan(WithGym(legs with { Gym = GymClass.Upper })).Limits.NoIncrease.ShouldBeFalse();
        Plan(WithGym(legs with { ReducedLoad = true })).Limits.NoIncrease.ShouldBeFalse();
        Plan(input with { ProtectedDates = new HashSet<DateOnly> { week.Quality.Date } }).Proposal?.Edits.ShouldNotContain(e => e.SessionId == week.Quality.Id);
    }

    [Theory]
    [InlineData(SpeedWorkout.SixtyOneTwenty, 8)]
    [InlineData(SpeedWorkout.FourHundreds, 8)]
    [InlineData(SpeedWorkout.EightHundreds, 5)]
    [InlineData(SpeedWorkout.FourByFour, 4)]
    [InlineData(SpeedWorkout.Threshold, 1)]
    public void Speed_work_replaces_one_quality_run_without_changing_distance(SpeedWorkout workout, int count)
    {
        var week = FortyEight();
        var run = WeeklySpeed.Build(week.Quality, Paces.Paces, workout);
        run.DistanceKm.ShouldBe(10);
        run.Steps[0].DistanceKm.ShouldBe(2);
        run.Steps[1].Times.ShouldBe(count);
        run.Steps[2].Kilometres.ShouldBeGreaterThanOrEqualTo(1);
        var (proposal, limits) = Plan(Evidence(week));
        var speed = proposal.ShouldNotBeNull() with
        {
            Edits = [new SessionEdit(run.Id, week.Quality, run, "speed")],
            WeekKmAfter = 48,
        };
        WeeklyProposalRules.Apply(week.Plan, speed, Today, new HashSet<DateOnly>(), limits).Sessions.ShouldContain(run);
        Should.Throw<DomainException>(() => WeeklyProposalRules.Apply(week.Plan, speed, Today, new HashSet<DateOnly>(), limits with { NoIncrease = true }));
    }

    [Fact]
    public void Speed_adjustments_preserve_totals_and_protect_benchmarks()
    {
        var week = FortyEight();
        var run = WeeklySpeed.Build(week.Quality, Paces.Paces, SpeedWorkout.FourByFour);
        var faster = WeeklySpeed.Build(run, Paces.Paces, SpeedWorkout.Faster);
        var slower = WeeklySpeed.Build(run, Paces.Paces, SpeedWorkout.Slower);
        var longer = WeeklySpeed.Build(run, Paces.Paces, SpeedWorkout.LongerRecovery);
        faster.Steps[1].Steps[0].FastestSecondsPerKm.ShouldBe(288);
        slower.Steps[1].Steps[0].SlowestSecondsPerKm.ShouldBe(303);
        longer.Steps[1].Steps[1].DurationSeconds.ShouldBe(210);
        faster.DistanceKm.ShouldBe(10);
        slower.DistanceKm.ShouldBe(10);
        longer.DistanceKm.ShouldBe(10);
        Should.Throw<DomainException>(() => WeeklySpeed.Build(run with { TimeTrial = true }, Paces.Paces, SpeedWorkout.Threshold));
        Should.Throw<DomainException>(() => WeeklySpeed.Build(week.Easy, Paces.Paces, SpeedWorkout.Threshold));
        Should.Throw<DomainException>(() => WeeklySpeed.Build(FortyEight(qualityKm: 6).Quality, Paces.Paces, SpeedWorkout.EightHundreds));
    }

    private static WeeklyEvidence Repeated(bool miss, SpeedWorkout workout = SpeedWorkout.SixtyOneTwenty)
    {
        var week = FortyEight();
        var next = WeeklySpeed.Build(week.Quality, Paces.Paces, workout);
        var block = next.Steps[1];
        var sessions = week.Plan.Sessions.Select(s => s.Id == next.Id ? next : s).ToList();
        var reviews = new List<PersonalWeekReview>();
        foreach (var days in new[] { 7, 14 })
        {
            var prior = WeeklySpeed.Build(week.Quality, Paces.Paces, workout) with { Id = Guid.NewGuid(), Date = next.Date.AddDays(-days) };
            sessions.Add(prior);
            var review = Good(Monday.AddDays(-days));
            var outcome = review.Sessions.Single() with
            {
                SessionId = prior.Id,
                WorkMinutesAtPace = miss ? 8 : 23,
                Reps = new RepRead(block.Times, block.Times, [], 5, miss ? 15 : 2, 90, block.Steps[1].DurationSeconds)
            };
            reviews.Add(review with { Sessions = [outcome] });
        }
        return Evidence(week, reviews: reviews) with { Plan = week.Plan with { Sessions = sessions } };
    }

    [Theory]
    [InlineData(true, SpeedWorkout.SixtyOneTwenty, 7, 135)]
    [InlineData(false, SpeedWorkout.SixtyOneTwenty, 9, 120)]
    [InlineData(false, SpeedWorkout.FourByFour, 4, 165)]
    public void Measured_repeats_adapt_one_workout_without_adding_distance(bool miss, SpeedWorkout workout, int count, int rest)
    {
        var evidence = Repeated(miss, workout);
        var (proposal, limits) = Plan(evidence);
        var edit = proposal.ShouldNotBeNull().Edits.Single();
        edit.After.Steps[1].Times.ShouldBe(count);
        edit.After.Steps[1].Steps[1].DurationSeconds.ShouldBe(rest);
        edit.After.Steps[1].Steps[0].ShouldBe(edit.Before.Steps[1].Steps[0]);
        edit.After.DistanceKm.ShouldBeLessThanOrEqualTo(edit.Before.DistanceKm);
        WeeklyProposalRules.Apply(evidence.Plan, proposal, Today, evidence.ProtectedDates, limits).Sessions.ShouldContain(edit.After);
        if (miss)
        {
            edit.After.DistanceKm.ShouldBeLessThan(edit.Before.DistanceKm);
            (count * (60 + rest)).ShouldBeLessThan(8 * (60 + 120));
        }
        else
            Should.Throw<DomainException>(() => WeeklyProposalRules.Apply(evidence.Plan, proposal, Today, evidence.ProtectedDates, limits with { NoIncrease = true }));
    }

    [Fact]
    public void Strain_coordinates_fewer_repetitions_with_a_lighter_week()
    {
        var evidence = Repeated(true) with
        {
            Feedback = [new PersonalFeedback(Today.AddDays(-1), 4, false, SessionType.LongRun) { Soreness = LegSoreness.Heavy }]
        };
        var (proposal, limits) = Plan(evidence);
        var edits = proposal.ShouldNotBeNull().Edits;
        edits.Single(e => e.Before.Type == SessionType.Intervals).After.Steps[1].Times.ShouldBe(7);
        edits.Any(e => e.Before.Type == SessionType.LongRun && e.After.DistanceKm < e.Before.DistanceKm).ShouldBeTrue();
        WeeklyProposalRules.Apply(evidence.Plan, proposal, Today, evidence.ProtectedDates, limits, evidence.Gym);
    }

    [Fact]
    public void Missing_traces_protected_days_and_time_trials_do_not_earn_more_reps()
    {
        var evidence = Repeated(false);
        var next = evidence.Plan.Sessions.Single(s => s.Date == Monday.AddDays(1));
        var assessment = WeeklyAssessments.Assess(evidence);
        RepeatProgression.Suggest(evidence with { Reviews = [evidence.Reviews[0]] }, assessment, next).ShouldBeNull();
        RepeatProgression.Suggest(evidence with { ProtectedDates = new HashSet<DateOnly> { next.Date } }, assessment, next).ShouldBeNull();
        RepeatProgression.Suggest(evidence, assessment, next with { TimeTrial = true }).ShouldBeNull();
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
    public void Coordinated_preview_grows_48_to_51_km_with_the_long_run_and_one_easy_km_and_leaves_gym_alone()
    {
        var week = FortyEight();
        var (proposal, limits) = Plan(Evidence(week));

        proposal.ShouldNotBeNull();
        proposal.WeekKmBefore.ShouldBe(48);
        proposal.WeekKmAfter.ShouldBe(51);
        proposal.Edits.Single(e => e.SessionId == week.Long.Id).After.DistanceKm.ShouldBe(26);
        proposal.Edits.Single(e => e.SessionId == week.Easy.Id).After.DistanceKm.ShouldBe(9);
        proposal.Edits.ShouldNotContain(e => e.Before.Type == SessionType.Strength);
        proposal.Edits.ShouldNotContain(e => e.SessionId == week.Quality.Id);

        var revised = WeeklyProposalRules.Apply(week.Plan, proposal, Today, new HashSet<DateOnly>(), limits);
        WeeklyPlanner.WeekKm(revised, Monday).ShouldBe(51);
        revised.Sessions.Single(s => s.Id == week.Quality.Id).ShouldBe(week.Quality);

        // Declining applies nothing: the plan is the plan it was.
        WeeklyPlanner.WeekKm(week.Plan, Monday).ShouldBe(48);
    }

    [Theory]
    [InlineData("hold")]
    [InlineData("ease")]
    [InlineData("missing")]
    [InlineData("stale")]
    [InlineData("duplicate")]
    public void Distance_progression_requires_two_consecutive_recent_progress_reviews(string history)
    {
        var week = FortyEight();
        var current = Good(Monday.AddDays(-7));
        var older = Good(Monday.AddDays(-21));
        IReadOnlyList<PersonalWeekReview> reviews = history switch
        {
            "hold" => [current, Good(Monday.AddDays(-14)) with { Verdict = PersonalVerdict.Hold }, older],
            "ease" => [current, Good(Monday.AddDays(-14)) with { Verdict = PersonalVerdict.Ease }, older],
            "missing" => [current, older],
            "stale" => [Good(Monday.AddDays(-14)), older],
            "duplicate" => [current, current, Good(Monday.AddDays(-14))],
            _ => throw new InvalidOperationException(),
        };

        // Complete recordings, recovery and already scheduled benchmarks isolate the review-history gate.
        var evidence = Evidence(week, reviews: reviews);
        var assessment = WeeklyAssessments.Assess(evidence);
        assessment.Recovery.Status.ShouldBe(RecoveryState.Good);
        WeeklyPlanner.Limits(evidence, assessment).NoIncrease.ShouldBeFalse();
        Plan(evidence).Proposal.ShouldBeNull();
        WeeklyPlanner.WeekKm(week.Plan, Monday).ShouldBe(48);
    }

    [Fact]
    public void Consecutive_progress_is_independent_of_review_order()
    {
        var week = FortyEight();
        var current = Good(Monday.AddDays(-7));
        var evidence = Evidence(week, reviews: [Good(Monday.AddDays(-14)), current]);
        var assessment = WeeklyAssessments.Assess(evidence);

        WeeklyPlanner.Propose(evidence, assessment, "stamp", current).ShouldNotBeNull().WeekKmAfter.ShouldBe(51);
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
        var week = FortyEight(22.5, extra: [trial], benchmarks: false);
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
        // Nothing grows. The one change is a slower start to the same easy long run.
        var held = Plan(evidence).Proposal.ShouldNotBeNull();
        held.Edits.ShouldHaveSingleItem().After.Title.ShouldBe("Long run with a patient start");
        held.WeekKmAfter.ShouldBe(held.WeekKmBefore);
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
    public void Gym_is_never_edited_without_knowing_what_the_runner_moved_or_did()
    {
        var week = FortyEight();
        var (proposal, limits) = Plan(Evidence(week));
        var lighter = week.LegDay with { DurationMinutes = 30, ReducedLoad = true };
        var withGym = proposal! with { Edits = [.. proposal.Edits, new SessionEdit(week.LegDay.Id, week.LegDay, lighter, "gym")] };

        Should.Throw<DomainException>(() => WeeklyProposalRules.Apply(week.Plan, withGym, Today, new HashSet<DateOnly>(), limits));
        var changed = week.Plan with { Sessions = [.. week.Plan.Sessions.Select(s => s.Id == week.LegDay.Id ? lighter : s)] };
        Should.Throw<DomainException>(() => PrescriptionRevision.EnsureOnlyFutureChanged(week.Plan, changed, Today));
    }

    [Fact]
    public void A_missing_time_trial_is_scheduled_in_place_of_a_quality_run_at_the_same_distance()
    {
        var week = FortyEight(benchmarks: false, qualityKm: 14);
        var (proposal, limits) = Plan(Evidence(week));

        var edit = proposal.ShouldNotBeNull().Edits.Single();
        edit.SessionId.ShouldBe(week.Quality.Id);
        edit.After.IsTimeTrial.ShouldBeTrue();
        edit.After.TimeTrial.ShouldBe(true);
        edit.After.DistanceKm.ShouldBe(14);
        edit.After.Steps.ShouldContain(s => s.Zone == PaceZone.Race && s.DistanceKm == 10);
        proposal.WeekKmAfter.ShouldBe(proposal.WeekKmBefore);
        proposal.Goal.Gaps.ShouldNotContain(g => g.Contains("10 km time trial", StringComparison.Ordinal));
        WeeklyProposalRules.Apply(week.Plan, proposal, Today, new HashSet<DateOnly>(), limits).Sessions.Single(s => s.Id == week.Quality.Id).IsTimeTrial.ShouldBeTrue();
    }

    [Fact]
    public void A_missing_marathon_pace_long_run_is_scheduled_on_a_long_run_of_24_km()
    {
        var week = FortyEight(benchmarks: false, extra:
        [
            new(Guid.NewGuid(), Monday.AddDays(17), SessionType.Tempo, "Benchmark", 9, PaceZone.Race,
                [new PrivateStep(StepKind.Run, 10, null, PaceZone.Race, 300, 310, "10 km effort", 1, [])], TimeTrial: true),
        ]);
        var (proposal, _) = Plan(Evidence(week));

        var edit = proposal.ShouldNotBeNull().Edits.Single();
        edit.SessionId.ShouldBe(week.Long.Id);
        edit.After.Type.ShouldBe(SessionType.LongRunRacePace);
        edit.After.DistanceKm.ShouldBe(24);
        WeeklyOperations.WorkMinutes(edit.After).ShouldBeGreaterThanOrEqualTo(WeeklyPlanner.QualifyingWorkMinutes);
        proposal.LongRun.ShouldBe(LongRunFormat.MarathonPaceBlocks);
    }

    [Fact]
    public void Benchmarks_wait_for_recovery_and_stop_at_the_assessment_deadline()
    {
        var week = FortyEight(benchmarks: false, qualityKm: 14);
        var sore = Plan(Evidence(week, feedback: [new PersonalFeedback(Today.AddDays(-1), 4, false, SessionType.Easy) { Soreness = LegSoreness.Heavy }]));
        sore.Proposal.ShouldNotBeNull().Edits.ShouldNotContain(e => e.After.IsTimeTrial);

        var late = RaceDay.AddDays(-27).AddDays(-(int)RaceDay.AddDays(-27).DayOfWeek + 1);
        var lateWeek = FortyEight(monday: late, benchmarks: false, qualityKm: 14);
        var evidence = Evidence(lateWeek, forWeek: late, today: late.AddDays(-1));
        var assessment = WeeklyAssessments.Assess(evidence);
        WeeklyPlanner.Benchmark(evidence, assessment, WeeklyPlanner.Limits(evidence, assessment),
            [.. lateWeek.Plan.Sessions.Where(s => s.Date >= late && s.Date < late.AddDays(7))]).ShouldBeNull();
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
