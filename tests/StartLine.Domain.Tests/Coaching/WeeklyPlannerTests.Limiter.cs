using Shouldly;
using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Coaching;

/// <summary>What holds the runner back shapes one session of that kind, and never makes anything harder. Synthetic plans only.</summary>
public partial class WeeklyPlannerTests
{
    private static PrivateStep Timed(StepKind kind, PaceZone zone, double seconds, double fast, double slow) => new(kind, null, seconds, zone, fast, slow, null, 1, []);

    private static PrivateStep Km(StepKind kind, double km) => new(kind, km, null, PaceZone.Easy, 370, 400, null, 1, []);

    private static PrivateSession Tempo(PrivateSession slot) => slot with
    {
        Type = SessionType.Tempo,
        Zone = PaceZone.Tempo,
        Title = "Tempo",
        TargetRpe = 7,
        Steps = [Km(StepKind.WarmUp, 2), Timed(StepKind.Run, PaceZone.Tempo, 1200, 320, 330), Km(StepKind.CoolDown, 4)],
    };

    private static PrivateSession Cruise(PrivateSession slot) => Tempo(slot) with
    {
        Type = SessionType.CruiseIntervals,
        Steps = [Km(StepKind.WarmUp, 2), new PrivateStep(StepKind.Repeat, null, null, null, null, null, null, 4,
            [Timed(StepKind.Run, PaceZone.Tempo, 360, 320, 330), Timed(StepKind.Recover, PaceZone.Recovery, 60, 400, 430)]), Km(StepKind.CoolDown, 4)],
    };

    /// <summary>Two weeks in which a session like <paramref name="past"/> fell short, with no matching rep history to go on.</summary>
    private static WeeklyEvidence Missed(Func<PrivateSession, PrivateSession> next, params Func<PrivateSession, PrivateSession>[] past)
    {
        var week = FortyEight();
        var quality = next(week.Quality);
        var priors = past.Select((shape, i) => shape(week.Quality) with { Id = Guid.NewGuid(), Date = week.Quality.Date.AddDays(-7 * (i + 1)) }).ToList();
        var reviews = priors.Select(p =>
        {
            var review = Good(Monday.AddDays(p.Date.DayNumber - week.Quality.Date.DayNumber));
            return review with { Verdict = PersonalVerdict.Hold, Sessions = [review.Sessions.Single() with { SessionId = p.Id, Date = p.Date, WorkMinutesAtPace = 8 }] };
        }).ToList();
        return Evidence(week, reviews: reviews) with { Plan = week.Plan with { Sessions = [.. week.Plan.Sessions.Select(s => s.Id == quality.Id ? quality : s), .. priors] } };
    }

    [Fact]
    public void A_tempo_that_keeps_falling_short_gets_a_target_it_can_hold()
    {
        var evidence = Missed(Tempo, Tempo, Tempo);
        PrivateWeekFocus.Limiter(evidence, WeeklyAssessments.Assess(evidence)).ShouldBe(TrainingLimiter.Threshold);
        var (proposal, limits) = Plan(evidence);

        var edit = proposal.ShouldNotBeNull().Edits.ShouldHaveSingleItem();
        limits.NoIncrease.ShouldBeTrue();
        (edit.After.Steps[1].FastestSecondsPerKm, edit.After.Steps[1].SlowestSecondsPerKm, edit.After.Steps[1].DurationSeconds).ShouldBe((323, 333, 1200));
        edit.After.DistanceKm.ShouldBe(edit.Before.DistanceKm, 0.001);
        proposal.WeekKmAfter.ShouldBe(proposal.WeekKmBefore);
        edit.Reason.ShouldBe("Tempo pace fell short in two recent weeks: 3 s/km slower, so the work holds to the end.");
        Accepted(evidence, proposal, limits).Sessions.ShouldContain(edit.After);
    }

    [Fact]
    public void Tempo_in_one_piece_and_in_reps_are_the_same_limiter_and_reps_get_more_rest_first()
    {
        var evidence = Missed(Cruise, Tempo, Cruise);
        PrivateWeekFocus.Limiter(evidence, WeeklyAssessments.Assess(evidence)).ShouldBe(TrainingLimiter.Threshold);
        var (proposal, limits) = Plan(evidence);

        var edit = proposal.ShouldNotBeNull().Edits.ShouldHaveSingleItem();
        edit.After.Steps[1].Steps[1].DurationSeconds.ShouldBe(90);
        edit.After.Steps[1].Steps[0].ShouldBe(edit.Before.Steps[1].Steps[0]);
        Accepted(evidence, proposal, limits);
    }

    [Fact]
    public void One_week_with_two_tempo_misses_is_one_miss_and_two_different_problems_only_hold()
    {
        var evidence = Missed(Tempo, Tempo);
        var second = Cruise(evidence.Plan.Sessions[0]) with { Id = Guid.NewGuid(), Date = Monday.AddDays(-4) };
        var outcome = evidence.Reviews[0].Sessions.Single();
        var twice = evidence with
        {
            Plan = evidence.Plan with { Sessions = [.. evidence.Plan.Sessions, second] },
            Reviews = [evidence.Reviews[0] with { Sessions = [outcome, outcome with { SessionId = second.Id, Date = second.Date }] }],
        };
        PrivateWeekFocus.Limiter(twice, WeeklyAssessments.Assess(twice)).ShouldBe(TrainingLimiter.Unclear);

        var fading = Missed(Tempo, Tempo, Tempo) with { Runs = FourWeeks(24, secondHalfHr: 160) };
        PrivateWeekFocus.Limiter(fading, WeeklyAssessments.Assess(fading)).ShouldBe(TrainingLimiter.Mixed);
        Plan(fading).Proposal.ShouldBeNull();
    }

    [Fact]
    public void The_limiter_never_touches_a_time_trial_or_a_protected_day()
    {
        var evidence = Missed(s => Tempo(s) with { TimeTrial = true }, Tempo, Tempo);
        Plan(evidence).Proposal.ShouldBeNull();

        evidence = Missed(Tempo, Tempo, Tempo);
        Plan(evidence with { ProtectedDates = new HashSet<DateOnly> { Monday.AddDays(1) } }).Proposal.ShouldBeNull();
    }

    [Fact]
    public void A_patient_start_keeps_the_distance_and_every_pace_easy_and_leaves_a_strong_finish_alone()
    {
        var plain = FortyEight().Long with { Steps = [new PrivateStep(StepKind.Run, 24, null, PaceZone.LongRun, 365, 395, "easy", 1, [])] };
        var patient = LimiterWorkouts.PatientStart(plain).ShouldNotBeNull();

        patient.Steps.Select(s => (s.DistanceKm, s.FastestSecondsPerKm, s.SlowestSecondsPerKm)).ShouldBe([(8, 380, 395), (16, 365, 395)]);
        patient.DistanceKm.ShouldBe(24);
        WeeklyOperations.WorkMinutes(patient).ShouldBe(0);
        LimiterWorkouts.PatientStart(patient).ShouldBeNull();   // already patient
        LimiterWorkouts.PatientStart(plain with { Steps = [plain.Steps[0] with { DistanceKm = 12 }] }).ShouldBeNull();
        LimiterWorkouts.PatientStart(WeeklyOperations.AsLongRun(plain, LongRunFormat.FastFinish, Paces.Paces)).ShouldBeNull();
    }

    [Fact]
    public void A_patient_start_in_a_wide_pace_range_is_still_an_easy_run_and_not_a_planned_pick_up()
    {
        var wide = FortyEight().Long with { Steps = [new PrivateStep(StepKind.Run, 24, null, PaceZone.LongRun, 395, 465, "easy", 1, [])] };
        WatchDurability.FasterSegments(LimiterWorkouts.PatientStart(wide).ShouldNotBeNull().Steps).ShouldBeEmpty();
    }

    [Fact]
    public void Misses_in_one_kind_of_session_ease_that_session_and_misses_in_both_ease_the_week()
    {
        // What the weekly review really says after the same miss two weeks running.
        WeeklyEvidence Eased(WeeklyEvidence evidence) => evidence with
        {
            Reviews = [.. evidence.Reviews.Select(r => r with { Verdict = PersonalVerdict.Ease, EaseSignals = ["A quality session fell short of its pace."] })],
        };
        var tempo = Eased(Missed(Tempo, Tempo, Tempo));
        WeeklyAssessments.Assess(tempo).Recovery.Status.ShouldBe(RecoveryState.Good);
        Plan(tempo).Proposal.ShouldNotBeNull().Edits.ShouldHaveSingleItem().Before.Type.ShouldBe(SessionType.Tempo);

        var other = tempo with { Reviews = [tempo.Reviews[0] with { EaseSignals = ["A quality session fell short of its pace.", "Sleep averaged 5.1 hours."] }, tempo.Reviews[1]] };
        WeeklyAssessments.Assess(other).Recovery.Status.ShouldBe(RecoveryState.Strained);

        var mixedKinds = Eased(Missed(Tempo, Tempo, s => s));
        WeeklyAssessments.Assess(mixedKinds).Recovery.Status.ShouldBe(RecoveryState.Strained);
    }

    [Fact]
    public void A_long_tempo_run_a_little_slower_is_easier_even_though_it_takes_longer()
    {
        PrivateSession LongTempo(PrivateSession slot) => Tempo(slot) with
        {
            Steps = [Km(StepKind.WarmUp, 2), new PrivateStep(StepKind.Run, 12, null, PaceZone.Tempo, 320, 330, null, 1, []), Km(StepKind.CoolDown, 2)],
        };
        var evidence = Missed(LongTempo, LongTempo, LongTempo);
        var (proposal, limits) = Plan(evidence);
        var edit = proposal.ShouldNotBeNull().Edits.ShouldHaveSingleItem();
        WeeklyOperations.WorkMinutes(edit.After).ShouldBeGreaterThan(WeeklyOperations.WorkMinutes(edit.Before) + 0.5);
        Accepted(evidence, proposal, limits).Sessions.ShouldContain(edit.After);
    }

    [Theory]
    [InlineData(SpeedWorkout.Slower, true)]
    [InlineData(SpeedWorkout.LongerRecovery, true)]
    [InlineData(SpeedWorkout.Faster, false)]
    public void A_held_week_takes_an_easier_workout_and_refuses_a_harder_one(SpeedWorkout workout, bool allowed)
    {
        var evidence = Missed(Cruise, Cruise, Cruise);
        var (proposal, limits) = Plan(evidence);
        var before = evidence.Plan.Sessions.Single(s => s.Date == Monday.AddDays(1));
        var after = WeeklySpeed.Build(before, Paces.Paces, workout);
        WeeklySpeed.IsEasier(before, after).ShouldBe(allowed);
        WeeklySpeed.IsEasier(after, before).ShouldBe(!allowed);

        var changed = proposal! with { Edits = [new SessionEdit(before.Id, before, after, "")] };
        if (allowed) Accepted(evidence, changed, limits).Sessions.ShouldContain(after);
        else Should.Throw<DomainException>(() => Accepted(evidence, changed, limits));
    }

    [Fact]
    public void Easier_means_no_part_of_the_work_is_more()
    {
        var before = Cruise(FortyEight().Quality);
        PrivateSession With(Func<PrivateStep, PrivateStep> work, Func<PrivateStep, PrivateStep> rest, int times = 4) =>
            before with { Steps = [before.Steps[0], before.Steps[1] with { Times = times, Steps = [work(before.Steps[1].Steps[0]), rest(before.Steps[1].Steps[1])] }, before.Steps[2]] };

        WeeklySpeed.IsEasier(before, With(w => w with { FastestSecondsPerKm = 325, SlowestSecondsPerKm = 335 }, r => r with { DurationSeconds = 45 })).ShouldBeFalse();
        WeeklySpeed.IsEasier(before, With(w => w with { DurationSeconds = 400 }, r => r)).ShouldBeFalse();
        WeeklySpeed.IsEasier(before, With(w => w with { FastestSecondsPerKm = null, SlowestSecondsPerKm = null }, r => r)).ShouldBeFalse();
        WeeklySpeed.IsEasier(before, With(w => w, r => r, times: 5)).ShouldBeFalse();
        // A rest by feel, and an easy float between reps, can't quietly get shorter.
        PrivateSession Rested(PrivateStep rest) => With(w => w, _ => rest);
        var jog = new PrivateStep(StepKind.Recover, 0.4, null, PaceZone.Recovery, null, null, "by feel", 1, []);
        WeeklySpeed.IsEasier(Rested(jog), Rested(jog with { DistanceKm = 0.1 })).ShouldBeFalse();
        WeeklySpeed.IsEasier(Rested(jog), Rested(jog)).ShouldBeTrue();
        var floated = Timed(StepKind.Run, PaceZone.Easy, 90, 370, 400);
        WeeklySpeed.IsEasier(Rested(floated), Rested(floated with { DurationSeconds = 45 })).ShouldBeFalse();
        WeeklySpeed.IsEasier(before, before with { TargetRpe = 9 }).ShouldBeFalse();
        WeeklySpeed.IsEasier(before, before with { Type = SessionType.Intervals }).ShouldBeFalse();
    }
}
