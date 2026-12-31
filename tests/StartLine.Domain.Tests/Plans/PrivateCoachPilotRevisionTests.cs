using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Plans;

public class PrivateCoachPilotRevisionTests
{
    private static readonly DateOnly Today = new(2026, 10, 8);
    private static readonly DateOnly Race = new(2026, 11, 7);
    private static readonly IReadOnlySet<DateOnly> Unprotected = new HashSet<DateOnly>();

    [Fact]
    public void Speed_review_resists_outliers_and_never_outruns_fitness_or_marathon_goal()
    {
        PrivateCoachPilotRevisionRules.ReviewPace([40, 41, 70], null).ShouldBe(Daniels.SecondsPerKm(41, 0.87));
        PrivateCoachPilotRevisionRules.ReviewPace([40, 42], null).ShouldBe(Daniels.SecondsPerKm(41, 0.87));
        PrivateCoachPilotRevisionRules.ReviewPace([35], TimeSpan.FromHours(3)).ShouldBe(Daniels.SecondsPerKm(35, 0.87));
        PrivateCoachPilotRevisionRules.ReviewPace([65], TimeSpan.FromHours(4)).ShouldBe(Daniels.SecondsPerKm(Daniels.Vdot(42195, 14400), 0.87));
    }

    [Fact]
    public void Marathon_speed_review_protects_taper_and_holds_increases_inside_six_weeks()
    {
        var plan = Prescription();
        plan = plan with { Sessions = [.. plan.Sessions.Where(s => s.Type != SessionType.Race), Run(Race, SessionType.Race, 42.195)] };
        Should.Throw<DomainException>(() => PrivateCoachPilotRevisionRules.Propose(plan, plan, PilotChangeKind.CalibratePaces, Today, Unprotected, paceShiftSeconds: 4));
        Should.Throw<DomainException>(() => PrivateCoachPilotRevisionRules.Propose(plan, plan, PilotChangeKind.CalibratePaces, Race.AddDays(-21), Unprotected, paceShiftSeconds: -4));
    }

    private static PrivateStep Step(double km, PaceZone zone = PaceZone.Easy) => new(StepKind.Run, km, null, zone, 360, 420, null, 1, []);
    private static PrivateSession Run(DateOnly date, SessionType type = SessionType.Easy, double km = 6) =>
        new(Guid.NewGuid(), date, type, "Synthetic run", type == SessionType.Tempo ? 7 : 4,
            type == SessionType.Tempo ? PaceZone.Tempo : PaceZone.Easy,
            [Step(km, type == SessionType.Tempo ? PaceZone.Tempo : PaceZone.Easy)]);

    private static PrivatePrescription Prescription() => new(1,
    [
        Run(Today), Run(Today.AddDays(1), SessionType.Tempo, 10), Run(Today.AddDays(3), SessionType.LongRun, 12),
        new(Guid.NewGuid(), Today.AddDays(4), SessionType.Strength, "Synthetic gym", 4, null, [], Gym: GymClass.Lower, DurationMinutes: 40, ReducedLoad: true),
        Run(Today.AddDays(5)), Run(Today.AddDays(7), SessionType.Tempo, 10), Run(Today.AddDays(10), SessionType.LongRun, 12),
        Run(Race.AddDays(-13)), Run(Race, SessionType.Race, 10),
    ], [.. Enum.GetValues<PaceZone>().Select(z => new PrivatePace(z, 360, 420))]);

    private static SavedPlan Plan(PrivatePrescription? prescription = null) => SavedPlan.CreatePrivate(Guid.NewGuid(), "Synthetic plan",
        new(null, "Synthetic race", 10, Race, TimeSpan.FromHours(1), [DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Sunday],
            DayOfWeek.Sunday, 25, Experience.Regular, [], Today, GeneratorVersion: 3, StartOn: Today), prescription ?? Prescription());

    [Fact]
    public void Recording_classification_replaces_only_own_judgement_without_changing_the_plan()
    {
        var plan = Plan(); var before = plan.Prescription; var activityId = Guid.NewGuid();
        plan.SetPilotRecordingFeedback(new(activityId, true, 9));
        plan.SetPilotRecordingFeedback(new(activityId, false, null));
        plan.PilotRecordingFeedback.ShouldBe([new PrivateRecordingFeedback(activityId, false, null)]);
        plan.Prescription.ShouldBeSameAs(before);
        plan.PilotBenchmarks.ShouldBeEmpty(); plan.PilotRevisions.ShouldBeEmpty();
        foreach (var invalid in new PrivateRecordingFeedback[] { new(Guid.Empty, true, 9), new(activityId, true, null), new(activityId, true, 7), new(activityId, true, 11), new(activityId, false, 9) })
            Should.Throw<DomainException>(() => plan.SetPilotRecordingFeedback(invalid));
        plan.DeletePilotRecordingFeedback(activityId);
        plan.PilotRecordingFeedback.ShouldBeEmpty();
    }

    [Fact]
    public void Assistant_access_and_weekly_easing_start_off_and_can_be_revoked_independently()
    {
        var plan = Plan();
        plan.PilotConsent.ShouldBe(new PrivateCoachPilotConsent());
        plan.SetPilotConsent(false, true);
        plan.PilotConsent.ShouldBe(new PrivateCoachPilotConsent(false, true));
        plan.SetPilotConsent(true, true);
        plan.PilotConsent.ShouldBe(new PrivateCoachPilotConsent(true, true));
        plan.SetPilotConsent(false, true);
        plan.PilotConsent.ShouldBe(new PrivateCoachPilotConsent(false, true));
        plan.SetPilotConsent(false, false);
        plan.PilotConsent.ShouldBe(new PrivateCoachPilotConsent());
    }

    [Fact]
    public void Hard_manual_benchmark_keeps_elapsed_time_separate_and_can_be_removed()
    {
        var plan = Plan();
        var result = new PrivateBenchmarkResult(Guid.NewGuid(), Today.AddDays(-1), 5, 1500, 9, PrivateBenchmarkKind.Benchmark);
        plan.AddPilotBenchmark(result, Today);
        plan.PilotBenchmarks.ShouldBe([result]);
        plan.PilotBenchmarks[0].ElapsedSeconds.ShouldBe(1500);
        plan.DeletePilotBenchmark(result.Id);
        plan.PilotBenchmarks.ShouldBeEmpty();
    }

    [Fact]
    public void Future_old_easy_and_invalid_manual_results_never_enter_saved_evidence()
    {
        var plan = Plan();
        var valid = new PrivateBenchmarkResult(Guid.NewGuid(), Today, 5, 1500, 9, PrivateBenchmarkKind.Benchmark);
        PrivateBenchmarkResult[] invalid =
        [
            valid with { Id = Guid.Empty }, valid with { Date = Today.AddDays(1) }, valid with { Date = Today.AddDays(-731) },
            valid with { DistanceKm = double.NaN }, valid with { DistanceKm = double.PositiveInfinity },
            valid with { DistanceKm = 0 }, valid with { DistanceKm = 61 }, valid with { ElapsedSeconds = 0 },
            valid with { ElapsedSeconds = 59 }, valid with { ElapsedSeconds = 86401 },
            valid with { ElapsedSeconds = 449 }, valid with { ElapsedSeconds = 9001 },
            valid with { Effort = 6 }, valid with { Effort = 11 }, valid with { Kind = (PrivateBenchmarkKind)999 },
        ];
        foreach (var result in invalid)
            Should.Throw<DomainException>(() => plan.AddPilotBenchmark(result, Today));
        plan.PilotBenchmarks.ShouldBeEmpty();
    }

    [Fact]
    public void Easing_one_week_keeps_today_quality_gym_logged_taper_and_race_exactly_as_written()
    {
        var before = Prescription();
        var protectedDays = new HashSet<DateOnly> { Today.AddDays(5) };
        var currentWeek = PrivateCoachPilotRevisionRules.Propose(before, before, PilotChangeKind.EaseWeek, Today, protectedDays);
        var nextWeek = PrivateCoachPilotRevisionRules.Propose(currentWeek, before, PilotChangeKind.EaseWeek, Today, protectedDays, weekStart: new(2026, 10, 12));

        nextWeek.Sessions.Select(s => s.Id).ShouldBe(before.Sessions.Select(s => s.Id));
        nextWeek.Sessions.Select(s => s.Date).ShouldBe(before.Sessions.Select(s => s.Date));
        nextWeek.Sessions.Single(s => s.Date == Today.AddDays(3)).DistanceKm.ShouldBe(10.2, 0.001);
        nextWeek.Sessions.Single(s => s.Date == Today.AddDays(10)).DistanceKm.ShouldBe(10.2, 0.001);
        foreach (var session in before.Sessions.Where(s => s.Type is SessionType.Tempo or SessionType.Strength or SessionType.Race
                     || s.Date == Today || protectedDays.Contains(s.Date) || s.Date >= Race.AddDays(-14)))
            PrescriptionRevision.Same(session, nextWeek.Sessions.Single(s => s.Id == session.Id)).ShouldBeTrue();
        PrivateCoachPilotRevisionRules.SamePaces(before.Paces, nextWeek.Paces).ShouldBeTrue();
    }

    [Fact]
    public void Easing_replaces_words_that_still_describe_the_original_hard_session_or_distance()
    {
        var before = Prescription();
        before = before with
        {
            Sessions = [.. before.Sessions.Select(s => s.Type == SessionType.Tempo
            ? s with { Notes = "Run 3 x 1 km hard at tempo." }
            : s.Type == SessionType.LongRun ? s with { Title = "12 km long run", Notes = "Complete all 12 km." } : s)]
        };
        var quality = before.Sessions.Single(s => s.Date == Today.AddDays(1));
        var easy = PrivateCoachPilotRevisionRules.Propose(before, before, PilotChangeKind.EaseSession, Today, Unprotected, sessionId: quality.Id);
        easy.Sessions.Single(s => s.Id == quality.Id).Notes.ShouldNotBeNull().ShouldNotContain("3 x 1 km");
        easy.Sessions.Single(s => s.Id == quality.Id).Notes.ShouldNotBeNull().ShouldContain("no fast repetitions");
        var week = PrivateCoachPilotRevisionRules.Propose(before, before, PilotChangeKind.EaseWeek, Today, Unprotected);
        var longRun = week.Sessions.Single(s => s.Date == Today.AddDays(3));
        longRun.Title.ShouldNotContain("12 km");
        longRun.Notes.ShouldNotBeNull().ShouldNotContain("12 km");
        longRun.DistanceKm.ShouldBe(10.2, 0.001);
    }

    [Fact]
    public void Repeated_easing_cannot_compound_beyond_fifteen_percent_of_the_written_plan()
    {
        var written = Prescription();
        var eased = PrivateCoachPilotRevisionRules.Propose(written, written, PilotChangeKind.EaseWeek, Today, Unprotected);
        Should.Throw<DomainException>(() => PrivateCoachPilotRevisionRules.Propose(eased, written, PilotChangeKind.EaseWeek, Today, Unprotected));
        eased.Sessions.Single(s => s.Date == Today.AddDays(3)).DistanceKm.ShouldBe(12 * 0.85, 0.001);

        var quality = written.Sessions.Single(s => s.Date == Today.AddDays(1));
        var easy = PrivateCoachPilotRevisionRules.Propose(written, written, PilotChangeKind.EaseSession, Today, Unprotected, sessionId: quality.Id);
        var replacement = easy.Sessions.Single(s => s.Id == quality.Id);
        replacement.Type.ShouldBe(SessionType.Easy);
        replacement.DistanceKm.ShouldBe(8.5, 0.001);
        Should.Throw<DomainException>(() => PrivateCoachPilotRevisionRules.Propose(easy, written, PilotChangeKind.EaseSession, Today, Unprotected, sessionId: quality.Id));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    [InlineData(-9)]
    [InlineData(int.MinValue)]
    public void Calibration_rejects_shifts_outside_the_eight_second_bound(int shift)
    {
        var plan = Prescription();
        Should.Throw<DomainException>(() => PrivateCoachPilotRevisionRules.Propose(plan, plan, PilotChangeKind.CalibratePaces, Today, Unprotected, paceShiftSeconds: shift));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(-8)]
    public void Calibration_changes_only_unprotected_future_quality_paces_and_keeps_distances_and_goal_paces(int shift)
    {
        var before = Prescription();
        var protectedDays = new HashSet<DateOnly> { Today.AddDays(7) };
        var after = PrivateCoachPilotRevisionRules.Propose(before, before, PilotChangeKind.CalibratePaces, Today, protectedDays, paceShiftSeconds: shift);

        after.Paces.Single(p => p.Zone == PaceZone.Tempo).FastestSecondsPerKm.ShouldBe(360 - shift);
        after.Paces.Single(p => p.Zone == PaceZone.Interval).SlowestSecondsPerKm.ShouldBe(420 - shift);
        foreach (var pace in before.Paces.Where(p => p.Zone is not (PaceZone.Tempo or PaceZone.Interval)))
            after.Paces.Single(p => p.Zone == pace.Zone).ShouldBe(pace);
        foreach (var session in before.Sessions)
        {
            var updated = after.Sessions.Single(s => s.Id == session.Id);
            updated.DistanceKm.ShouldBe(session.DistanceKm);
            if (session.Date == Today.AddDays(1))
                updated.Steps[0].FastestSecondsPerKm.ShouldBe(360 - shift);
            else
                PrescriptionRevision.Same(session, updated).ShouldBeTrue();
        }
    }

    [Fact]
    public void A_future_time_trial_keeps_its_original_work_even_in_an_interval_zone()
    {
        var before = Prescription();
        var trial = before.Sessions.Single(s => s.Date == Today.AddDays(1)) with
        {
            TimeTrial = true,
            Type = SessionType.Intervals,
            Steps = [Step(5, PaceZone.Interval)]
        };
        before = before with { Sessions = [.. before.Sessions.Select(s => s.Id == trial.Id ? trial : s)] };
        var after = PrivateCoachPilotRevisionRules.Propose(before, before, PilotChangeKind.CalibratePaces, Today, Unprotected, paceShiftSeconds: 8);
        PrescriptionRevision.Same(trial, after.Sessions.Single(s => s.Id == trial.Id)).ShouldBeTrue();
        after.Sessions.Single(s => s.Date == Today.AddDays(7)).Steps[0].FastestSecondsPerKm.ShouldBe(352);
    }

    [Fact]
    public void Calibrating_duration_repetitions_keeps_their_seconds_and_repeat_count_fixed()
    {
        var before = Prescription();
        var quality = before.Sessions.Single(s => s.Date == Today.AddDays(1));
        quality = quality with
        {
            Steps = [new(StepKind.Repeat, null, null, null, null, null, null, 3,
            [new(StepKind.Run, null, 300, PaceZone.Tempo, 360, 420, "Controlled effort", 1, [])])]
        };
        before = before with { Sessions = [.. before.Sessions.Select(s => s.Id == quality.Id ? quality : s)] };
        var after = PrivateCoachPilotRevisionRules.Propose(before, before, PilotChangeKind.CalibratePaces, Today, Unprotected, paceShiftSeconds: 8);
        var updated = after.Sessions.Single(s => s.Id == quality.Id);
        updated.Steps[0].Times.ShouldBe(3);
        updated.Steps[0].Steps[0].DurationSeconds.ShouldBe(300);
        updated.Steps[0].Steps[0].FastestSecondsPerKm.ShouldBe(352);
        var longer = updated with { Steps = [updated.Steps[0] with { Times = 4 }] };
        Should.Throw<DomainException>(() => PrivateCoachPilotRevisionRules.EnsureSafe(before,
            after with { Sessions = [.. after.Sessions.Select(s => s.Id == quality.Id ? longer : s)] }, Today, Unprotected));
    }

    [Fact]
    public void Calibration_updates_matching_pace_words_in_nested_steps_titles_and_notes()
    {
        var before = Prescription();
        var quality = before.Sessions.Single(s => s.Date == Today.AddDays(1));
        var quoted = quality with
        {
            Title = "Tempo at 6:00–7:00/km",
            Notes = "3 repeats at 6:00-7:00/km; recover at 7:00–8:00/km.",
            Steps = [new(StepKind.Repeat, null, null, null, null, null, null, 3,
                [Step(1, PaceZone.Tempo) with { Effort = "Controlled 6:00–7:00/km" }, Step(0.3) with { Effort = "Recovery 7:00–8:00/km" }])],
        };
        before = before with { Sessions = [.. before.Sessions.Select(s => s.Id == quality.Id ? quoted : s)] };
        var after = PrivateCoachPilotRevisionRules.Propose(before, before, PilotChangeKind.CalibratePaces, Today, Unprotected, paceShiftSeconds: 8);
        var changed = after.Sessions.Single(s => s.Id == quality.Id);
        changed.Title.ShouldBe("Tempo at 5:52–6:52/km");
        changed.Notes.ShouldBe("3 repeats at 5:52-6:52/km; recover at 7:00–8:00/km.");
        changed.Steps[0].Steps[0].Effort.ShouldBe("Controlled 5:52–6:52/km");
        changed.Steps[0].Steps[1].Effort.ShouldBe("Recovery 7:00–8:00/km");
    }

    [Fact]
    public void Taper_today_logged_and_out_of_horizon_sessions_cannot_be_selected_for_easing()
    {
        var plan = Prescription();
        var quality = plan.Sessions.Single(s => s.Date == Today.AddDays(1));
        Should.Throw<DomainException>(() => PrivateCoachPilotRevisionRules.Propose(plan, plan, PilotChangeKind.EaseSession, Today,
            new HashSet<DateOnly> { quality.Date }, sessionId: quality.Id));
        Should.Throw<DomainException>(() => PrivateCoachPilotRevisionRules.Propose(plan, plan, PilotChangeKind.EaseSession, quality.Date,
            Unprotected, sessionId: quality.Id));
        Should.Throw<DomainException>(() => PrivateCoachPilotRevisionRules.Propose(plan, plan, PilotChangeKind.EaseSession,
            Today.AddDays(-14), Unprotected, sessionId: quality.Id));
        foreach (var kind in new[] { PilotChangeKind.EaseWeek, PilotChangeKind.EaseSession, PilotChangeKind.CalibratePaces })
            Should.Throw<DomainException>(() => PrivateCoachPilotRevisionRules.Propose(plan, plan, kind, Race.AddDays(-14), Unprotected,
                sessionId: kind == PilotChangeKind.EaseSession ? quality.Id : null, paceShiftSeconds: kind == PilotChangeKind.CalibratePaces ? 1 : null));
    }

    [Fact]
    public void Safety_validation_rejects_identity_date_race_gym_logged_and_distance_overwrites()
    {
        var before = Prescription();
        var quality = before.Sessions.Single(s => s.Date == Today.AddDays(1));
        var race = before.Sessions.Single(s => s.Type == SessionType.Race);
        var gym = before.Sessions.Single(s => s.Type == SessionType.Strength);
        PrivatePrescription Replace(PrivateSession replacement) => before with { Sessions = [.. before.Sessions.Select(s => s.Id == replacement.Id ? replacement : s)] };
        PrivatePrescription[] invalid =
        [
            before with { Sessions = [.. before.Sessions.Skip(1)] },
            before with { Sessions = [.. before.Sessions, quality with { Id = Guid.NewGuid() }] },
            Replace(quality with { Date = quality.Date.AddDays(1) }), Replace(quality with { Steps = [Step(11)] }),
            Replace(race with { Title = "Changed race" }), Replace(gym with { DurationMinutes = 30 }),
            Replace(quality with { Title = "Overwritten logged workout" }),
        ];
        foreach (var after in invalid)
            Should.Throw<DomainException>(() => PrivateCoachPilotRevisionRules.EnsureSafe(before, after, Today, new HashSet<DateOnly> { quality.Date }));
    }

    [Fact]
    public void Applying_a_revision_keeps_plan_identity_inputs_and_durable_before_after_receipt()
    {
        var plan = Plan(); var before = plan.Prescription!; var id = plan.Id; var inputs = plan.Inputs;
        var after = PrivateCoachPilotRevisionRules.Propose(before, before, PilotChangeKind.EaseWeek, Today, Unprotected);
        var receipt = new PrivateCoachPilotRevision(Guid.NewGuid(), new(2026, 10, 8, 9, 0, 0, TimeSpan.Zero), PilotChangeKind.EaseWeek,
            "Synthetic fatigue", false, "synthetic-receipt", null, before.Sessions, after.Sessions, before.Paces, after.Paces);
        plan.ReviseByPilot(after, receipt, Today, Unprotected);

        plan.Id.ShouldBe(id); plan.Inputs.ShouldBe(inputs); plan.Prescription.ShouldBeSameAs(after);
        plan.PilotRevisions.ShouldBe([receipt]); plan.WrittenForPilot().ShouldBeSameAs(before);
        Should.Throw<DomainException>(() => plan.ReviseByPilot(after, receipt, Today, Unprotected));
        plan.PilotRevisions.Count.ShouldBe(1);
        plan.Archive();
        Should.Throw<DomainException>(() => plan.ReviseByPilot(after, receipt with { Id = Guid.NewGuid(), ReceiptHash = "second" }, Today, Unprotected));
    }
}
