using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Plans;

public class PrivateCoachReadinessTests
{
    private static readonly DateOnly Today = new(2026, 10, 21);
    private static readonly Guid PlanId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly HashSet<DateOnly> NoDates = [];
    private static readonly HashSet<Guid> NoIds = [];

    private static PrivateSession Quality(DateOnly date, double fast = 300, int repeats = 4, bool timed = false) =>
        new(Guid.NewGuid(), date, SessionType.Intervals, "Intervals at 5:00–5:10/km", 7, PaceZone.Interval,
        [new(StepKind.WarmUp, 2, null, PaceZone.Easy, 390, 450, "easy", 1, []),
            new(StepKind.Repeat, null, null, null, null, null, null, repeats,
                [new(StepKind.Run, timed ? null : 1, timed ? 300 : null, PaceZone.Interval, fast, fast + 10, "Work at 5:00–5:10/km", 1, []),
                    new(StepKind.Recover, .25, null, PaceZone.Recovery, 450, 600, "Full recovery", 1, [])]),
            new(StepKind.CoolDown, 1, null, PaceZone.Easy, 390, 450, "easy", 1, [])],
        "Work at 5:00–5:10/km; recover at 7:30–10:00/km.");

    private static PrivatePrescription Plan(bool timed = false) => new(1,
        [Quality(Today.AddDays(-14), timed: timed), Quality(Today.AddDays(-7), timed: timed), Quality(Today.AddDays(2), timed: timed),
            new(Guid.NewGuid(), Today.AddDays(70), SessionType.Race, "Synthetic race", 8, PaceZone.Race,
                [new(StepKind.Run, 10, null, PaceZone.Race, 330, 340, null, 1, [])])],
        [.. Enum.GetValues<PaceZone>().Select(zone => new PrivatePace(zone, 360, 420))]);

    private static SessionCheckIn Feedback(PrivateSession session, bool? met = true, int? effort = 5,
        CheckInStatus status = CheckInStatus.Done, PainLevel pain = PainLevel.None) =>
        SessionCheckIn.Create(PlanId, session.Date, session.Type, new(status, effort, pain, TargetsMet: met));

    private static List<SessionCheckIn> Strong(PrivatePrescription plan) =>
        plan.Sessions.Where(s => s.Date < Today).Select(s => Feedback(s)).ToList();

    private static PrivateCoachReadiness Assess(PrivatePrescription plan, IReadOnlyList<SessionCheckIn> entries,
        HashSet<DateOnly>? protectedDates = null, HashSet<DateOnly>? blockedDates = null, HashSet<Guid>? consumed = null) =>
        PrivateCoachReadiness.Assess(plan, plan, entries, Today, protectedDates ?? NoDates, blockedDates ?? NoDates, consumed ?? NoIds);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Repeated_comfortable_on_target_workouts_progress_only_work_pace_with_the_same_reps_recovery_and_goal(bool timed)
    {
        var before = Plan(timed); var result = Assess(before, Strong(before));
        result.Verdict.ShouldBe(PrivateCoachVerdict.Progress); result.Kind.ShouldBe(PilotChangeKind.ProgressSession);
        result.EvidenceIds.Count.ShouldBe(2);
        var after = PrivateCoachPilotRevisionRules.Propose(before, before, result.Kind!.Value, Today, NoDates, sessionId: result.SessionId);
        var old = before.Sessions.Single(s => s.Id == result.SessionId); var changed = after.Sessions.Single(s => s.Id == old.Id);
        changed.Type.ShouldBe(old.Type); changed.TargetRpe.ShouldBe(old.TargetRpe);
        changed.Steps[1].Times.ShouldBe(old.Steps[1].Times);
        changed.Steps[1].Steps[0].FastestSecondsPerKm.ShouldBe(297);
        changed.Steps[1].Steps[0].DistanceKm.ShouldBe(old.Steps[1].Steps[0].DistanceKm);
        changed.Steps[1].Steps[0].DurationSeconds.ShouldBe(old.Steps[1].Steps[0].DurationSeconds);
        changed.Steps[1].Steps[1].ShouldBe(old.Steps[1].Steps[1]);
        changed.Steps[0].ShouldBe(old.Steps[0]); changed.Steps[2].ShouldBe(old.Steps[2]);
        changed.Title.ShouldContain("4:57–5:07"); changed.Notes.ShouldNotBeNull().ShouldContain("recover at 7:30–10:00");
        foreach (var untouched in before.Sessions.Where(s => s.Id != old.Id))
            PrescriptionRevision.Same(untouched, after.Sessions.Single(s => s.Id == untouched.Id)).ShouldBeTrue();
        PrivateCoachPilotRevisionRules.SamePaces(before.Paces, after.Paces).ShouldBeTrue();
    }

    [Theory]
    [InlineData(null, 5)]
    [InlineData(true, null)]
    [InlineData(true, 7)]
    public void An_unknown_result_tick_or_normal_effort_is_a_hold_not_a_reason_to_make_training_harder(bool? met, int? effort)
    {
        var plan = Plan(); var entries = plan.Sessions.Where(s => s.Date < Today).Select(s => Feedback(s, met, effort)).ToList();
        Assess(plan, entries).Verdict.ShouldBe(PrivateCoachVerdict.Hold);
    }

    [Fact]
    public void One_good_workout_or_reusing_consumed_evidence_does_not_progress()
    {
        var plan = Plan(); var entries = Strong(plan);
        Assess(plan, entries.Take(1).ToList()).Verdict.ShouldBe(PrivateCoachVerdict.Hold);
        Assess(plan, entries, consumed: [entries[0].Id]).Verdict.ShouldBe(PrivateCoachVerdict.Hold);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_workout_already_written_with_more_work_or_a_faster_pace_keeps_its_existing_progression(bool faster)
    {
        var plan = Plan(); var future = plan.Sessions.Single(s => s.Date == Today.AddDays(2));
        plan = plan with
        {
            Sessions = [.. plan.Sessions.Select(s => s.Id == future.Id
            ? Quality(s.Date, fast: faster ? 295 : 300, repeats: faster ? 4 : 5) with { Id = s.Id } : s)]
        };
        var assessment = Assess(plan, Strong(plan));
        assessment.Verdict.ShouldBe(PrivateCoachVerdict.Hold); assessment.Summary.ShouldContain("already increases");
    }

    [Fact]
    public void Two_missed_work_targets_ease_the_work_pace_without_turning_the_quality_workout_into_an_easy_run()
    {
        var original = Plan(); var sessions = original.Sessions.ToList();
        sessions[0] = Quality(Today.AddDays(-6)); sessions[1] = Quality(Today.AddDays(-2));
        var plan = original with { Sessions = sessions };
        var entries = sessions.Where(s => s.Date < Today).Select(s => Feedback(s, met: false, effort: 7)).ToList();
        var result = Assess(plan, entries); result.Kind.ShouldBe(PilotChangeKind.EaseIntensity);
        var after = PrivateCoachPilotRevisionRules.Propose(plan, plan, result.Kind!.Value, Today, NoDates, sessionId: result.SessionId);
        var changed = after.Sessions.Single(s => s.Id == result.SessionId);
        changed.Type.ShouldBe(SessionType.Intervals); changed.Steps[1].Times.ShouldBe(4);
        changed.Steps[1].Steps[0].FastestSecondsPerKm.ShouldBe(303);
        changed.Steps[1].Steps[1].ShouldBe(plan.Sessions.Single(s => s.Id == result.SessionId).Steps[1].Steps[1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_workout_already_written_easier_after_missed_targets_is_held_instead_of_reduced_again(bool slower)
    {
        var original = Plan(); var sessions = original.Sessions.ToList();
        sessions[0] = Quality(Today.AddDays(-6)); sessions[1] = Quality(Today.AddDays(-2));
        sessions[2] = Quality(Today.AddDays(2), fast: slower ? 320 : 300, repeats: slower ? 4 : 3);
        var plan = original with { Sessions = sessions };
        var entries = sessions.Where(s => s.Date < Today).Select(s => Feedback(s, met: false, effort: 7)).ToList();
        var result = Assess(plan, entries);
        result.Verdict.ShouldBe(PrivateCoachVerdict.Hold); result.Summary.ShouldContain("already eases");
    }

    [Fact]
    public void Work_target_confirmation_is_an_editable_own_answer_and_cannot_claim_a_skipped_or_replaced_workout_was_met()
    {
        var quality = Quality(Today.AddDays(-1)); var entry = Feedback(quality);
        var id = entry.Id; entry.TargetsMet.ShouldBe(true);
        entry.Answer(entry.Answers with { TargetsMet = false }); entry.TargetsMet.ShouldBe(false); entry.Id.ShouldBe(id);
        entry.Answer(entry.Answers with { TargetsMet = null }); entry.TargetsMet.ShouldBeNull();
        Should.Throw<DomainException>(() => entry.Answer(entry.Answers with { Status = CheckInStatus.Skipped, Effort = null, TargetsMet = false }));
        Should.Throw<DomainException>(() => entry.Answer(entry.Answers with { Status = CheckInStatus.CutShort, TargetsMet = true }));
        Should.Throw<DomainException>(() => entry.Answer(entry.Answers with { ActualSessionType = SessionType.Easy, TargetsMet = true }));
    }

    [Fact]
    public void Mixed_recent_results_and_reported_pain_block_progression()
    {
        var plan = Plan(); var entries = Strong(plan);
        entries[1].Answer(entries[1].Answers with { Pain = PainLevel.Niggle });
        Assess(plan, entries).Verdict.ShouldBe(PrivateCoachVerdict.Hold);
        entries[1].Answer(entries[1].Answers with { Pain = PainLevel.None, TargetsMet = false });
        Assess(plan, entries).Verdict.ShouldBe(PrivateCoachVerdict.Hold);
    }

    [Fact]
    public void Logged_days_cutback_and_return_weeks_are_not_progressed()
    {
        var plan = Plan(); var entries = Strong(plan); var date = Today.AddDays(2);
        Assess(plan, entries, protectedDates: [date]).Verdict.ShouldBe(PrivateCoachVerdict.Hold);
        Assess(plan, entries, blockedDates: [date]).Verdict.ShouldBe(PrivateCoachVerdict.Hold);
    }

    [Theory]
    [InlineData(SessionType.Easy)]
    [InlineData(SessionType.EasyWithStrides)]
    [InlineData(SessionType.Hills)]
    [InlineData(SessionType.Race)]
    public void Easy_running_strides_hills_and_races_do_not_supply_interval_progression_evidence(SessionType type)
    {
        var session = Quality(Today) with { Type = type };
        PrivateCoachReadiness.IsQuality(session).ShouldBeFalse();
    }

    [Fact]
    public void Repeated_intensity_changes_cannot_run_away_beyond_ten_percent_of_the_written_workout()
    {
        var written = Plan(); var current = written; var id = current.Sessions.Single(s => s.Date == Today.AddDays(2)).Id;
        for (var i = 0; i < 10; i++)
            current = PrivateCoachPilotRevisionRules.Propose(current, written, PilotChangeKind.ProgressSession, Today, NoDates, sessionId: id);
        current.Sessions.Single(s => s.Id == id).Steps[1].Steps[0].FastestSecondsPerKm.ShouldBe(270);
        Should.Throw<DomainException>(() => PrivateCoachPilotRevisionRules.Propose(current, written,
            PilotChangeKind.ProgressSession, Today, NoDates, sessionId: id));
    }

    [Fact]
    public void Today_taper_and_effort_only_work_do_not_gain_a_pace_target()
    {
        var plan = Plan(); var id = plan.Sessions.Single(s => s.Date == Today.AddDays(2)).Id;
        Should.Throw<DomainException>(() => PrivateCoachPilotRevisionRules.Propose(plan, plan,
            PilotChangeKind.ProgressSession, Today.AddDays(2), NoDates, sessionId: id));
        var quality = plan.Sessions.Single(s => s.Id == id);
        quality = quality with { Steps = [new(StepKind.Run, 4, null, PaceZone.Interval, null, null, "Smooth and controlled", 1, [])] };
        PrivateCoachReadiness.IsQuality(quality).ShouldBeFalse();
        var taper = plan.Sessions.Single(s => s.Type == SessionType.Race).Date.AddDays(-14);
        PrivateCoachReadiness.Assess(plan, plan, [], taper, NoDates, NoDates, NoIds).Verdict.ShouldBe(PrivateCoachVerdict.Hold);
    }
}
