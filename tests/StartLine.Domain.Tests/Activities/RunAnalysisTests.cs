using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Activities;

public sealed class RunAnalysisTests
{
    private const double GoalPace = 300;
    private static readonly PaceRange Easy = new(Pace.FromSecondsPerKilometre(400), Pace.FromSecondsPerKilometre(460));
    private static readonly PaceRange Work = new(Pace.FromSecondsPerKilometre(290), Pace.FromSecondsPerKilometre(310));
    private static readonly DateOnly RaceDay = DateOnly.FromDateTime(RunBuilder.Start.UtcDateTime);

    private static PlannedSessionMatch Race(double km = 21.1) =>
        new("Synthetic plan", SessionType.Race, "Race day", km, GoalPace, GoalPace, GoalPaceSecondsPerKm: GoalPace);

    private static PlannedSessionMatch EasyRun(SessionType type, double km) =>
        new("Synthetic plan", type, type.ToString(), km, 400, 460, EasyFastestPaceSecondsPerKm: 400, EasySlowestPaceSecondsPerKm: 460)
        { Steps = [new(StepKind.Run, DistanceKm: km, Zone: PaceZone.Easy, Pace: Easy)] };

    private static RunAnalysis Of(Activity run, RunContext? context = null) =>
        RunAnalysis.Of(run, SessionAssessment.Assess(run, allowWindows: context?.OnlyRunThatDay ?? true), context ?? new RunContext());

    /// <summary>A half that starts 15 s/km quicker than its target and slows from 13 km, heart rate no higher.</summary>
    private static Activity FadedHalf(int lateHeartRate = 165) =>
        new RunBuilder().Run(13_000, 285, heartRate: 166).Run(7300, 360, heartRate: lateHeartRate).Record(Race());

    private static CauseKind[] Causes(RunAnalysis analysis) => [.. analysis.Causes.Select(c => c.Kind)];

    [Fact]
    public void A_long_race_is_read_in_five_km_sections_and_keeps_the_last_bit()
    {
        var analysis = Of(FadedHalf());

        analysis.Sections.Select(s => (s.FromKm, s.ToKm)).ShouldBe([(0, 5), (5, 10), (10, 15), (15, 20), (20, 20.3)]);
        analysis.Sections.Select(s => s.Reading).ShouldBe([SectionReading.Quicker, SectionReading.Quicker, SectionReading.Slower, SectionReading.Slower, SectionReading.Slower]);
        analysis.Sections[0].OffBySecondsPerKm.ShouldBe(15);
        analysis.Sections[3].OffBySecondsPerKm.ShouldBe(60);
        analysis.Sections.ShouldAllBe(s => s.HeartRate != null && s.ClimbMetres != null);
    }

    [Theory]
    [InlineData(5, 1)]
    [InlineData(10, 2)]
    [InlineData(15, 5)]
    public void Shorter_runs_use_shorter_sections(double km, int sectionKm) => RunAnalysis.SectionKm(km).ShouldBe(sectionKm);

    [Fact]
    public void Where_a_race_changed_comes_with_the_paces_on_both_sides()
    {
        var shift = Of(FadedHalf()).Shift.ShouldNotBeNull();

        shift.FromKm.ShouldBe(13);
        shift.ToKm.ShouldBe(20);
        shift.BeforePaceSecondsPerKm.ShouldBe(285, tolerance: 0.5);
        shift.AfterPaceSecondsPerKm.ShouldBe(360, tolerance: 0.5);
        shift.SlowerBySecondsPerKm.ShouldBe(75);
        (shift.HeartRateBefore, shift.HeartRateAfter).ShouldBe((166, 165));
    }

    [Fact]
    public void One_slow_last_kilometre_is_not_where_a_run_changed()
    {
        Of(new RunBuilder().Run(20_000, 300).Run(300, 500).Record(Race())).Shift.ShouldBeNull();
        Of(new RunBuilder().Run(9000, 300).Run(1000, 303).Record(Race(10))).Shift.ShouldBeNull();
    }

    [Fact]
    public void A_race_that_went_to_plan_gets_no_explanations()
    {
        var analysis = Of(new RunBuilder().Run(21_100, 299).Record(Race()), new RunContext(LongRunsKnown: 5, LongestKm: 8, AnsweredSessions: 20, SkippedSessions: 15, HardDaysBefore: 3));

        analysis.Causes.ShouldBeEmpty();
        analysis.Unknowns.ShouldBeEmpty();
        analysis.Facts.Select(f => f.Kind).ShouldBe([RunFactKind.OnTargetPace, RunFactKind.EvenPace]);
        analysis.Focus.ShouldBe([FocusKind.RecoverFirst]);
    }

    [Theory]
    [InlineData(240, RunFactKind.QuickerThanTarget)]
    [InlineData(290, RunFactKind.QuickerThanTarget)]
    [InlineData(295, RunFactKind.OnTargetPace)]
    [InlineData(305, RunFactKind.OnTargetPace)]
    [InlineData(330, null)]
    public void Quicker_than_target_is_not_on_target(double pace, RunFactKind? expected)
    {
        var fact = Of(new RunBuilder().Run(21_100, pace).Record(Race())).Facts.SingleOrDefault(f => f.Kind is RunFactKind.OnTargetPace or RunFactKind.QuickerThanTarget);
        fact?.Kind.ShouldBe(expected!.Value);
        (fact is null).ShouldBe(expected is null);
        if (expected == RunFactKind.QuickerThanTarget) fact!.Value.ShouldBe(300 - pace);
    }

    [Fact]
    public void A_quick_pace_only_went_well_when_it_lasted_the_race()
    {
        static FactTone Tone(RunAnalysis analysis) => analysis.Facts.Single(f => f.Kind == RunFactKind.QuickerThanTarget).Tone;

        Tone(Of(new RunBuilder().Run(21_100, 270).Record(Race()))).ShouldBe(FactTone.Good);
        Tone(Of(new RunBuilder().Run(12_000, 270).Record(Race()))).ShouldBe(FactTone.Neutral);
        Tone(Of(new RunBuilder().Run(21_100, 270).Record(Race()), new RunContext(Finished: false))).ShouldBe(FactTone.Neutral);
    }

    [Fact]
    public void Too_few_kilometres_leave_the_pacing_unknown_instead_of_even()
    {
        var brief = Of(new RunBuilder().Run(3500, 360).Record());
        brief.Facts.ShouldNotContain(f => f.Kind == RunFactKind.EvenPace);
        brief.Unknowns.ShouldBe([UnknownKind.PaceChange]);

        var enough = Of(new RunBuilder().Run(4000, 360).Record());
        enough.Facts.ShouldContain(f => f.Kind == RunFactKind.EvenPace);
        enough.Unknowns.ShouldBeEmpty();
    }

    [Fact]
    public void A_pace_that_goes_up_and_down_is_not_even()
    {
        var steps = Of(new RunBuilder().Run(1000, 340).Run(1000, 380).Run(1000, 340).Run(1000, 380).Run(1000, 340).Record());

        steps.Facts.ShouldNotContain(f => f.Kind == RunFactKind.EvenPace);
        steps.Facts.Single(f => f.Kind == RunFactKind.PaceVaried).ShouldBe(new(RunFactKind.PaceVaried, FactTone.Neutral, 40));
        steps.Unknowns.ShouldBeEmpty();
    }

    [Fact]
    public void Without_history_only_what_the_recording_shows_is_offered_and_the_rest_is_unknown()
    {
        var analysis = Of(FadedHalf());

        Causes(analysis).ShouldBe([CauseKind.Pacing, CauseKind.TiredLegs]);
        analysis.Unknowns.ShouldBe([UnknownKind.WeatherFuelAndSleep, UnknownKind.RecentTraining, UnknownKind.HowItFelt, UnknownKind.RaceTarget]);
    }

    [Fact]
    public void Tired_legs_need_a_heart_rate_that_did_not_rise_or_a_cramp_the_runner_reported()
    {
        Causes(Of(FadedHalf(lateHeartRate: 178))).ShouldNotContain(CauseKind.TiredLegs);
        Causes(Of(FadedHalf(), new RunContext(UseHeartRate: false))).ShouldNotContain(CauseKind.TiredLegs);
        Causes(Of(FadedHalf(lateHeartRate: 178), new RunContext(CheckIn: new(CheckInStatus.Done, 9, Cramps: true)))).ShouldContain(CauseKind.TiredLegs);
    }

    [Fact]
    public void Climbing_is_only_offered_when_the_slower_part_climbed()
    {
        var hilly = new RunBuilder().Run(12_000, 300).Run(9000, 340, climbMetres: 180).Record(Race());
        var flat = new RunBuilder().Run(12_000, 300).Run(9000, 340).Record(Race());

        Of(hilly).Causes.Single(c => c.Kind == CauseKind.Climbing).Value.ShouldBe(20);
        Causes(Of(flat)).ShouldNotContain(CauseKind.Climbing);
    }

    [Fact]
    public void Endurance_needs_known_long_runs_before_it_is_offered()
    {
        Causes(Of(FadedHalf(), new RunContext(LongRunsKnown: 2, LongestKm: 9))).ShouldNotContain(CauseKind.Endurance);
        Causes(Of(FadedHalf(), new RunContext(LongRunsKnown: 3, LongestKm: 18))).ShouldNotContain(CauseKind.Endurance);
        var cause = Of(FadedHalf(), new RunContext(LongRunsKnown: 3, LongestKm: 9)).Causes.Single(c => c.Kind == CauseKind.Endurance);
        (cause.Value, cause.Other).ShouldBe((9, 12.7));
        Causes(Of(FadedHalf(), new RunContext(LongRunsKnown: 3, LongestKm: 18, Endurance: EnduranceStatus.Fading))).ShouldContain(CauseKind.LongRunsFading);
    }

    [Theory]
    [InlineData(7, 7, false)]
    [InlineData(10, 2, false)]
    [InlineData(10, 3, true)]
    public void Missed_training_needs_enough_answers_to_judge(int answered, int skipped, bool offered) =>
        Causes(Of(FadedHalf(), new RunContext(AnsweredSessions: answered, SkippedSessions: skipped))).Contains(CauseKind.MissedTraining).ShouldBe(offered);

    private static RunContext With(double km, double secondsPerKm, bool hard, int daysBefore = 14) =>
        new(Efforts: [new(new(RaceDay.AddDays(-daysBefore), km * 1000, TimeSpan.FromSeconds(km * secondsPerKm)), hard)]);

    [Fact]
    public void A_race_target_is_only_questioned_by_a_hard_run()
    {
        Of(FadedHalf()).Goal!.Kind.ShouldBe(GoalEvidenceKind.NotEnoughEvidence);
        // An easy run is slow on purpose, so it can't show the target was too quick, but a quick one proves it was in reach.
        Of(FadedHalf(), With(10, 360, hard: false)).Goal!.Kind.ShouldBe(GoalEvidenceKind.NotEnoughEvidence);
        Of(FadedHalf(), With(10, 285, hard: false)).Goal!.Kind.ShouldBe(GoalEvidenceKind.Supported);
        Of(FadedHalf(), With(10, 298, hard: true)).Goal!.Kind.ShouldBe(GoalEvidenceKind.Stretch);

        var tooQuick = Of(FadedHalf(), With(10, 330, hard: true));
        tooQuick.Goal!.Kind.ShouldBe(GoalEvidenceKind.TooQuick);
        tooQuick.Goal.EffortSeconds.ShouldBe(3300);
        Causes(tooQuick).ShouldContain(CauseKind.Target);
        Of(FadedHalf(), With(10, 330, hard: true, daysBefore: 60)).Goal!.Kind.ShouldBe(GoalEvidenceKind.NotEnoughEvidence);
    }

    [Fact]
    public void A_5k_says_too_little_about_a_marathon_target()
    {
        var marathon = new RunBuilder().Run(25_000, 300).Run(17_000, 380).Record(Race(42.2));

        Of(marathon, With(5, 330, hard: true)).Goal!.Kind.ShouldBe(GoalEvidenceKind.NotEnoughEvidence);
        Of(marathon, With(10, 330, hard: true)).Goal!.Kind.ShouldBe(GoalEvidenceKind.TooQuick);
    }

    [Fact]
    public void An_unfinished_race_is_explained_only_once_the_runner_says_so()
    {
        var short_ = new RunBuilder().Run(12_000, 299).Record(Race());

        Of(short_).Unknowns.ShouldBeEmpty();
        Of(short_, new RunContext(Finished: false, HardDaysBefore: 2)).Causes.ShouldBe([new(CauseKind.TiredBeforehand, 2)]);
    }

    [Fact]
    public void Pain_comes_first_whatever_the_watch_shows()
    {
        var run = new RunBuilder().Run(8000, 430, heartRate: 140).Record(EasyRun(SessionType.Easy, 8));
        var analysis = Of(run, new RunContext(CheckIn: new(CheckInStatus.Done, 3, PainLevel.ChangedRunning)));

        analysis.Causes.ShouldBe([new(CauseKind.Pain)]);
        analysis.Focus[0].ShouldBe(FocusKind.SortThePain);
    }

    [Fact]
    public void An_easy_run_that_slows_is_not_a_problem_but_a_long_run_that_slows_is()
    {
        var easy = Of(new RunBuilder().Run(5000, 410, heartRate: 140).Run(4000, 440, heartRate: 140).Record(EasyRun(SessionType.Easy, 9)));
        var longRun = Of(new RunBuilder().Run(10_000, 410, heartRate: 140).Run(6000, 450, heartRate: 140).Record(EasyRun(SessionType.LongRun, 16)));

        easy.Facts.Single(f => f.Kind == RunFactKind.SlowedDown).Tone.ShouldBe(FactTone.Neutral);
        easy.Causes.ShouldBeEmpty();
        longRun.Facts.Single(f => f.Kind == RunFactKind.SlowedDown).Tone.ShouldBe(FactTone.Watch);
        longRun.Unknowns.ShouldContain(UnknownKind.WeatherFuelAndSleep);
    }

    [Fact]
    public void A_climbing_heart_rate_at_a_steady_pace_is_only_said_when_the_pace_held()
    {
        var climbed = Of(new RunBuilder().Run(8000, 420, heartRate: 138).Run(8000, 420, heartRate: 152).Record(EasyRun(SessionType.LongRun, 16)));
        var slowed = Of(new RunBuilder().Run(8000, 420, heartRate: 140).Run(8000, 460, heartRate: 140).Record(EasyRun(SessionType.LongRun, 16)));

        climbed.Facts.Select(f => f.Kind).ShouldContain(RunFactKind.HeartRateClimbed);
        climbed.Focus.ShouldBe([FocusKind.KeepEasyEasy]);
        slowed.Facts.Select(f => f.Kind).ShouldNotContain(RunFactKind.HeartRateClimbed);
    }

    [Fact]
    public void Reps_are_compared_first_to_last_and_the_run_is_not_cut_into_sections()
    {
        static PlannedSessionMatch Session() => new("Synthetic plan", SessionType.CruiseIntervals, "Cruise intervals", 9.5, null, null,
            Shape: WorkShape.Reps, WorkKm: 6, WorkFastestPaceSecondsPerKm: 290, WorkSlowestPaceSecondsPerKm: 310, RepMetres: 2000)
        {
            Steps = [new(StepKind.WarmUp, DistanceKm: 2, Zone: PaceZone.Easy, Pace: Easy),
                new(StepKind.Repeat, Times: 3, Block: new([new(StepKind.Run, DistanceKm: 2, Zone: PaceZone.Tempo, Pace: Work), new(StepKind.Recover, Duration: TimeSpan.FromMinutes(1))])),
                new(StepKind.CoolDown, DistanceKm: 1.5, Zone: PaceZone.Easy, Pace: Easy)],
        };
        static Activity Reps(params double[] paces)
        {
            var run = new RunBuilder().Run(2000, 430);
            foreach (var pace in paces) run = run.Run(2000, pace).Stand(60);
            return run.Run(1500, 430).Record(Session());
        }

        var held = Of(Reps(300, 300, 302));
        var faded = Of(Reps(292, 300, 309));

        held.Sections.ShouldBeEmpty();
        held.Facts.ShouldContain(f => f.Kind == RunFactKind.RepsHeld);
        faded.Facts.Single(f => f.Kind == RunFactKind.RepsFaded).Value!.Value.ShouldBe(17, tolerance: 1);
        faded.Focus.ShouldContain(FocusKind.EvenReps);
    }

    [Fact]
    public void With_two_runs_that_day_neither_is_held_to_the_session_except_the_race_itself()
    {
        var jog = new RunBuilder().Run(2000, 400).Record(Race());
        var context = new RunContext(OnlyRunThatDay: false);

        Of(jog, context).Purpose.ShouldBe(SessionPurpose.Unstructured);
        Of(jog, context).Goal.ShouldBeNull();
        Of(FadedHalf(), context).Purpose.ShouldBe(SessionPurpose.Race);
    }

    [Fact]
    public void Only_a_similar_earlier_run_of_the_same_kind_is_compared()
    {
        var now = new RunBuilder().Run(10_000, 420, heartRate: 142).Record(EasyRun(SessionType.LongRun, 10));
        Activity Earlier(PlannedSessionMatch planned, double km, double pace, int daysBefore) => Activity.Record(now.RunnerId,
            new RunBuilder().Run(km * 1000, pace, heartRate: 150).Build(), RaceDay.AddDays(-daysBefore), [planned]);

        Of(now, new RunContext(EarlierRuns: [Earlier(EasyRun(SessionType.Easy, 10), 10, 430, 3), Earlier(EasyRun(SessionType.LongRun, 16), 16, 430, 7)])).Previous.ShouldBeNull();
        var previous = Of(now, new RunContext(EarlierRuns: [Earlier(EasyRun(SessionType.LongRun, 11), 11, 435, 14), Earlier(EasyRun(SessionType.LongRun, 10), 10, 430, 7)])).Previous.ShouldNotBeNull();
        previous.Date.ShouldBe(RaceDay.AddDays(-7));
        previous.SlowerBySecondsPerKm.ShouldBe(-10);
        previous.HeartRateHigherBy.ShouldBe(-8);
    }

    [Fact]
    public void Heart_rate_is_left_out_everywhere_without_consent()
    {
        var analysis = Of(FadedHalf(), new RunContext(UseHeartRate: false));

        analysis.Sections.ShouldAllBe(s => s.HeartRate == null);
        (analysis.Shift!.HeartRateBefore, analysis.Shift.HeartRateAfter).ShouldBe((null, null));
        analysis.Unknowns.ShouldContain(UnknownKind.HeartRate);
    }

    [Fact]
    public void No_more_than_three_things_to_work_on()
    {
        var context = With(10, 330, hard: true) with { LongRunsKnown = 4, LongestKm = 9, AnsweredSessions = 20, SkippedSessions = 10, HardDaysBefore = 2 };

        Of(FadedHalf(), context).Focus.ShouldBe([FocusKind.RecoverFirst, FocusKind.StartSlower, FocusKind.LongerLongRuns]);
    }
}
