using Shouldly;
using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Coaching;

/// <summary>Synthetic runner and plan only: a Tuesday threshold session, a Wednesday easy run, a Sunday long run.</summary>
public class PersonalCoachTests
{
    private static readonly DateOnly Week = new(2026, 11, 2);      // the Monday of the week reviewed
    private static readonly DateOnly Today = Week.AddDays(7);      // the Monday after
    private static readonly DateOnly Race = new(2027, 2, 27);
    private static readonly PersonalCoachLimits Limits = PersonalCoachLimits.FromMaxHeartRate(196);

    private static PrivateStep Easy(double km, PaceZone zone = PaceZone.Easy) => new(StepKind.Run, km, null, zone, 395, 435, "easy", 1, []);

    private static PrivateSession Threshold(DateOnly date) => new(Guid.NewGuid(), date, SessionType.CruiseIntervals, "Threshold 3 x 8 min", 8, PaceZone.Tempo,
    [
        new(StepKind.WarmUp, 2, null, PaceZone.Easy, 395, 435, null, 1, []),
        new(StepKind.Repeat, null, null, null, null, null, null, 3,
        [
            new(StepKind.Run, null, 480, PaceZone.Tempo, 298, 305, "comfortably hard", 1, []),
            new(StepKind.Recover, null, 120, PaceZone.Recovery, 420, 480, "easy jog", 1, []),
        ]),
        new(StepKind.CoolDown, 2, null, PaceZone.Easy, 395, 435, null, 1, []),
    ]);

    private static PrivatePrescription Plan(DateOnly? raceDate = null, Func<DateOnly, PrivateSession?>? thursday = null)
    {
        var race = raceDate ?? Race;
        List<PrivateSession> sessions = [];
        for (var monday = Week.AddDays(-28); monday.AddDays(6) < race; monday = monday.AddDays(7))
        {
            sessions.Add(new(Guid.NewGuid(), monday, SessionType.Strength, "Upper body gym", 6, null, [], Gym: GymClass.Upper, DurationMinutes: 45));
            sessions.Add(Threshold(monday.AddDays(1)));
            sessions.Add(new(Guid.NewGuid(), monday.AddDays(2), SessionType.Easy, "Easy run", 3, PaceZone.Easy, [Easy(6)]));
            if (thursday?.Invoke(monday.AddDays(3)) is { } t) sessions.Add(t);
            sessions.Add(new(Guid.NewGuid(), monday.AddDays(6), SessionType.LongRun, "Long run", 4, PaceZone.LongRun, [Easy(12, PaceZone.LongRun)]));
        }

        sessions.Add(new(Guid.NewGuid(), race, SessionType.Race, "Race", 9, PaceZone.Race,
            [new(StepKind.Run, 21.0975, null, PaceZone.Race, 308, 313, "goal half pace 5:08-5:13", 1, [])]));
        return new(1, sessions, [.. Enum.GetValues<PaceZone>().Select(z => z switch
        {
            PaceZone.Tempo => new PrivatePace(z, 298, 305),
            PaceZone.Interval => new PrivatePace(z, 275, 282),
            PaceZone.Race => new PrivatePace(z, 308, 313),
            _ => new PrivatePace(z, 395, 435),
        })]);
    }

    /// <summary>A run built from (km, seconds per km, heart rate) pieces, sampled every 5 seconds.</summary>
    private static PersonalRun Run(DateOnly date, double load, params (double Km, double Pace, int Hr)[] pieces)
    {
        var samples = new List<ActivitySample> { new(TimeSpan.Zero, 0, null, pieces[0].Hr) };
        double t = 0, d = 0;
        foreach (var (km, pace, hr) in pieces)
        {
            var end = d + (km * 1000);
            while (d < end - 0.001)
            {
                t += 5;
                d = Math.Min(end, d + (5000 / pace));
                samples.Add(new ActivitySample(TimeSpan.FromSeconds(t), d, null, hr));
            }
        }

        return new PersonalRun(date, pieces.Sum(p => p.Km), load, samples);
    }

    private static PersonalRun QualityDone(DateOnly date, double load = 120) =>
        Run(date, load, (2, 420, 135), (1.6, 300, 176), (0.3, 450, 150), (1.6, 300, 178), (0.3, 450, 150), (1.6, 300, 180), (2, 420, 140));

    private static List<PersonalRun> History(double load = 100) =>
        [.. Enumerable.Range(1, 4).SelectMany(w => new[]
        {
            Run(Week.AddDays(-7 * w + 1), load, (10, 400, 145)),
            Run(Week.AddDays(-7 * w + 6), load, (12, 420, 145)),
        })];

    private static List<PersonalRecovery> Recovery(Func<DateOnly, PersonalRecovery?>? thisWeek = null) =>
        [.. Enumerable.Range(-28, 35).Select(i => Week.AddDays(i)).Select(d =>
            (d >= Week ? thisWeek?.Invoke(d) : null) ?? new PersonalRecovery(d, 54, true, 7))];

    private static PersonalWeekReview Review(PrivatePrescription plan, IEnumerable<PersonalRun> week, List<PersonalRun>? history = null,
        List<PersonalRecovery>? recovery = null, PersonalWeekReview? previous = null, DateOnly? race = null) =>
        PersonalCoach.Review(new PersonalWeekInput(Week, Today, race ?? Race, plan, [.. (history ?? History()), .. week],
            recovery ?? Recovery(), Limits, new HashSet<DateOnly>(), previous));

    private static IEnumerable<PersonalRun> AsPlanned(double load = 100, int easyHr = 140) =>
    [
        QualityDone(Week.AddDays(1), load),
        Run(Week.AddDays(2), load / 2, (6, 420, easyHr)),
        Run(Week.AddDays(6), load, (12, 420, 145)),
    ];

    [Fact]
    public void Easy_heart_rate_cap_is_about_76_percent_of_max_and_long_runs_five_beats_more()
    {
        Limits.EasyHeartRateCap.ShouldBe(150);
        Limits.LongRunHeartRateCap.ShouldBe(155);
    }

    [Fact]
    public void A_week_run_as_planned_with_easy_runs_easy_and_work_at_pace_progresses_without_changing_anything()
    {
        // 80 + 40 + 80 this week against 200 a week before: a steady load.
        var review = Review(Plan(), AsPlanned(load: 80));

        review.Verdict.ShouldBe(PersonalVerdict.Progress);
        review.Change.Kind.ShouldBe(CoachChangeKind.None);
        review.Flags.ShouldBeEmpty();
        review.Wins.ShouldContain(w => w.Contains("work pace held", StringComparison.Ordinal));
        review.Signals.RunsDone.ShouldBe(3);
    }

    [Fact]
    public void A_long_run_done_a_day_early_is_flagged_with_the_day_it_was_actually_run()
    {
        var week = new[] { QualityDone(Week.AddDays(1)), Run(Week.AddDays(2), 50, (6, 420, 140)), Run(Week.AddDays(5), 100, (12, 420, 170)) };

        var review = Review(Plan(), week);

        review.Flags.ShouldContain("Long run (run Sat 7 Nov, planned Sun 8 Nov): 100% of recorded time above an estimated 155 bpm easy-effort guide.");
    }

    [Theory]
    [InlineData(5)]
    [InlineData(12)]
    public void A_run_before_the_new_plan_began_cannot_be_used_to_grade_its_first_long_run(double nearbyKm)
    {
        var full = Plan();
        var first = Week.AddDays(6);
        var plan = full with
        {
            Sessions = [.. full.Sessions.Where(s => s.Date >= first)
            .Select(s => s.Date == first ? s with { Title = "Today: Easy long run" } : s)]
        };
        var running = new[] { Run(Week, 50, (4, 420, 140)), Run(Week.AddDays(3), 50, (7, 420, 140)), Run(first.AddDays(-1), 50, (nearbyKm, 420, 170)) };

        var review = Review(plan, running);

        review.Signals.RunsPlanned.ShouldBe(1);
        review.Signals.RunsDone.ShouldBe(0);
        review.Signals.DoneKm.ShouldBe(11 + nearbyKm);
        review.Sessions.Single().DoneKm.ShouldBe(0);
        review.Sessions.Single().DoneOn.ShouldBeNull();
        review.Sessions.Single().ShareAboveCap.ShouldBeNull();
        review.Sessions.Single().Title.ShouldBe("Easy long run");
        review.Flags.ShouldBeEmpty();
        review.EvidenceNotes.ShouldContain(n => n.Contains("only part of the reviewed week", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(30)]
    public void An_incompatible_nearby_run_cannot_supply_the_missing_long_runs_heart_rate(double km)
    {
        var running = new[] { QualityDone(Week.AddDays(1)), Run(Week.AddDays(2), 50, (6, 420, 140)), Run(Week.AddDays(5), 100, (km, 420, 170)) };
        var review = Review(Plan(), running);
        var longRun = review.Sessions.Single(s => s.Date == Week.AddDays(6));
        review.Signals.DoneKm.ShouldBe(Math.Round(running.Sum(r => r.Kilometres), 1));
        review.Signals.RunsDone.ShouldBe(2);
        longRun.DoneKm.ShouldBe(0);
        longRun.ShareAboveCap.ShouldBeNull();
        review.Flags.ShouldNotContain(f => f.Contains("Long run", StringComparison.Ordinal));
    }

    [Fact]
    public void Competing_nearby_runs_leave_the_planned_session_unverified()
    {
        var running = new[] { QualityDone(Week.AddDays(1)), Run(Week.AddDays(3), 50, (6, 420, 170)),
            Run(Week.AddDays(4), 50, (6.5, 420, 170)), Run(Week.AddDays(6), 100, (12, 420, 145)) };
        var review = Review(Plan(), running);
        var easy = review.Sessions.Single(s => s.Date == Week.AddDays(2));
        easy.DoneOn.ShouldBeNull();
        easy.DoneKm.ShouldBe(0);
        easy.ShareAboveCap.ShouldBeNull();
        review.Signals.RunsDone.ShouldBe(2);
    }

    [Fact]
    public void A_partial_same_day_run_is_matched_without_being_claimed_as_a_completed_session()
    {
        var running = new[] { QualityDone(Week.AddDays(1)), Run(Week.AddDays(2), 50, (2, 420, 140)), Run(Week.AddDays(6), 100, (12, 420, 145)) };
        var review = Review(Plan(), running);
        review.Signals.RunsMatched.ShouldBe(3);
        review.Signals.RunsDone.ShouldBe(2);
        review.EvidenceNotes.ShouldContain(n => n.Contains("2 km of 6 km scheduled", StringComparison.Ordinal));
    }

    [Fact]
    public void Missing_summary_distance_with_heart_rate_is_unknown_rather_than_a_failed_easy_run()
    {
        var running = new[] { QualityDone(Week.AddDays(1)), Run(Week.AddDays(2), 50, (6, 420, 170)) with { Kilometres = 0 },
            Run(Week.AddDays(6), 100, (12, 420, 145)) };
        var review = Review(Plan(), running);
        review.Sessions.Single(s => s.Date == Week.AddDays(2)).ShareAboveCap.ShouldBeNull();
        review.Flags.ShouldNotContain(f => f.Contains("Easy run", StringComparison.Ordinal));
        review.EvidenceNotes.ShouldContain(n => n.Contains("total may be incomplete", StringComparison.Ordinal));
    }

    [Fact]
    public void Older_saved_reviews_are_reconciled_for_display_without_rewriting_the_original()
    {
        var full = Plan(); var first = Week.AddDays(6);
        var session = full.Sessions.Single(s => s.Date == first);
        var plan = full with { Sessions = [.. full.Sessions.Where(s => s.Date >= first)] };
        var title = "Today: Easy long run";
        var oldFlag = "Today: Easy long run (run Sat 7 Nov, planned Sun 8 Nov): 100% of it above 155 bpm. Easy should stay under.";
        var legacy = new PersonalWeekReview(Week, PersonalVerdict.Hold, [], [oldFlag], [],
            new(12, 22, 1, 1, 0, 0, null, null, 0, null, null, null),
            [new(session.Id, first, title, 12, 12, first.AddDays(-1), 1, null, null)], CoachChange.None, null);

        var displayed = PersonalCoach.ForDisplay(legacy, plan);
        displayed.Signals.RunsDone.ShouldBe(0);
        displayed.Signals.DoneKm.ShouldBe(22);
        displayed.Flags.ShouldBeEmpty();
        displayed.Sessions.Single().Title.ShouldBe("Easy long run");
        displayed.EvidenceNotes.ShouldNotBeEmpty();
        legacy.Flags.ShouldBe([oldFlag]);
        legacy.Signals.RunsDone.ShouldBe(1);
        PersonalCoach.ForDisplay(displayed, plan).EvidenceNotes.ShouldBe(displayed.EvidenceNotes);
    }

    [Fact]
    public void An_easy_run_above_the_cap_is_flagged_and_the_week_holds()
    {
        var review = Review(Plan(), AsPlanned(load: 110, easyHr: 160));

        review.Verdict.ShouldBe(PersonalVerdict.Hold);
        review.Flags.ShouldContain(f => f.Contains("above an estimated 150 bpm", StringComparison.Ordinal));
        review.Change.Kind.ShouldBe(CoachChangeKind.None);
    }

    [Fact]
    public void Two_reasons_to_ease_make_this_week_fifteen_percent_lighter_and_never_more()
    {
        var review = Review(Plan(), AsPlanned(load: 300), recovery: Recovery(d => new PersonalRecovery(d, 54, true, 5)));

        review.Verdict.ShouldBe(PersonalVerdict.Ease);
        review.EaseSignals.Count.ShouldBe(2);
        review.Change.Kind.ShouldBe(CoachChangeKind.LighterWeek);
        review.Change.WeekStart.ShouldBe(Today);
        review.Change.Factor.ShouldBe(PersonalCoach.LightestWeek);
    }

    [Fact]
    public void One_reason_to_ease_is_a_one_off_until_it_shows_again_the_next_week()
    {
        var shortSleep = Recovery(d => new PersonalRecovery(d, 54, true, 5));
        var once = Review(Plan(), AsPlanned(load: 110), recovery: shortSleep);
        once.Verdict.ShouldBe(PersonalVerdict.Hold);
        once.Change.Kind.ShouldBe(CoachChangeKind.None);

        var twice = Review(Plan(), AsPlanned(load: 110), recovery: shortSleep, previous: once);
        twice.Verdict.ShouldBe(PersonalVerdict.Ease);
        twice.Change.Kind.ShouldBe(CoachChangeKind.LighterWeek);
    }

    [Fact]
    public void Three_reasons_to_ease_turn_this_weeks_next_quality_session_into_an_easy_run()
    {
        var plan = Plan();
        var review = Review(plan, AsPlanned(load: 300), recovery: Recovery(d => new PersonalRecovery(d, 62, true, 5)));

        review.EaseSignals.Count.ShouldBe(3);
        review.Change.Kind.ShouldBe(CoachChangeKind.EasyInstead);
        review.Change.SessionId.ShouldBe(plan.Sessions.Single(s => s.Date == Today.AddDays(1)).Id);
    }

    [Fact]
    public void A_quality_session_well_short_of_its_pace_counts_as_a_reason_to_ease()
    {
        var slow = new[] { Run(Week.AddDays(1), 100, (10, 380, 160)), Run(Week.AddDays(2), 50, (6, 420, 140)), Run(Week.AddDays(6), 100, (12, 420, 145)) };
        var review = Review(Plan(), slow);

        review.Flags.ShouldContain(f => f.Contains("at work pace", StringComparison.Ordinal));
        review.EaseSignals.ShouldContain(s => s.Contains("quality session", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(PaceZone.Tempo)]
    [InlineData(PaceZone.Interval)]
    [InlineData(PaceZone.Race)]
    public void Effort_only_distance_work_counts_as_completed_without_a_work_pace_win_or_miss(PaceZone zone)
    {
        var date = Week.AddDays(1);
        var plan = Plan();
        var original = plan.Sessions.Single(s => s.Date == date && s.Type != SessionType.Strength);
        var benchmark = original with
        {
            Type = SessionType.Intervals,
            Title = "Synthetic benchmark",
            Zone = zone,
            Steps =
            [
                new(StepKind.WarmUp, 2, null, PaceZone.Easy, 395, 435, null, 1, []),
                new(StepKind.Run, 5, null, zone, null, null, "Benchmark: hard, even effort; record elapsed time", 1, []),
                new(StepKind.CoolDown, 1, null, PaceZone.Easy, 395, 435, null, 1, []),
            ],
        };
        plan = plan with { Sessions = [.. plan.Sessions.Select(s => s.Id == original.Id ? benchmark : s)] };
        var week = AsPlanned().ToArray();
        week[0] = Run(date, 100, (8, 420, 160));

        var review = Review(plan, week);
        var outcome = review.Sessions.Single(s => s.Date == date);

        outcome.DoneKm.ShouldBe(8);
        outcome.WorkMinutesPlanned.ShouldBeNull();
        outcome.WorkMinutesAtPace.ShouldBeNull();
        review.Signals.RunsDone.ShouldBe(3);
        review.Flags.ShouldNotContain(f => f.Contains("at work pace", StringComparison.Ordinal));
        review.Wins.ShouldNotContain(w => w.Contains("work pace held", StringComparison.Ordinal));
        review.EaseSignals.ShouldBeEmpty();
        review.Change.Kind.ShouldBe(CoachChangeKind.None);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("stationary")]
    [InlineData("partial")]
    [InlineData("valid-slow")]
    public void Only_sufficient_pace_data_can_turn_a_completed_threshold_run_into_a_reason_to_ease(string trace)
    {
        var date = Week.AddDays(1);
        var week = AsPlanned().ToArray();
        week[0] = Run(date, 100, (9, 380, 160));
        week[0] = trace switch
        {
            "missing" => week[0] with { Samples = [] },
            "stationary" => week[0] with
            {
                Samples = [.. week[0].Samples.Select(sample => sample with { DistanceMetres = 0 })],
            },
            "partial" => week[0] with { Samples = [.. week[0].Samples.Take(61)] },
            _ => week[0],
        };

        // Short sleep is one genuine reason to ease. A false pace signal would tip the coach into a revision.
        var review = Review(Plan(), week, recovery: Recovery(d => new PersonalRecovery(d, 54, true, 5)));
        var threshold = review.Sessions.Single(s => s.Date == date);

        review.Signals.RunsDone.ShouldBe(3);
        threshold.DoneKm.ShouldBe(9);
        threshold.WorkMinutesPlanned.ShouldBe(24);
        if (trace == "valid-slow")
        {
            threshold.WorkMinutesAtPace.ShouldBe(0);
            review.EaseSignals.Count.ShouldBe(2);
            review.Verdict.ShouldBe(PersonalVerdict.Ease);
            review.Change.Kind.ShouldBe(CoachChangeKind.LighterWeek);
        }
        else
        {
            threshold.WorkMinutesAtPace.ShouldBeNull();
            review.EaseSignals.Count.ShouldBe(1);
            review.Flags.ShouldNotContain(flag => flag.Contains("at work pace", StringComparison.Ordinal));
            review.Verdict.ShouldBe(PersonalVerdict.Hold);
            review.Change.Kind.ShouldBe(CoachChangeKind.None);
        }
    }

    [Theory]
    [InlineData("missing-work")]
    [InlineData("missing-start")]
    [InlineData("rebased-start")]
    [InlineData("late-start")]
    [InlineData("missing-tail")]
    [InlineData("internal-gap")]
    public void Plenty_of_samples_cannot_establish_work_pace_when_part_of_the_run_is_missing(string trace)
    {
        var date = Week.AddDays(1);
        var week = AsPlanned().ToArray();
        var completed = week[0];
        var afterWarmUp = completed.Samples.Where(s => s.DistanceMetres >= 2000).ToArray();
        week[0] = completed with
        {
            Samples = trace switch
            {
                // The remaining warm-up and cool-down alone exceed the 24 minutes of planned work.
                "missing-work" => [.. completed.Samples.Where(s => s.DistanceMetres <= 2000 || s.DistanceMetres >= 7400)],
                "missing-start" => afterWarmUp,
                "rebased-start" => [.. afterWarmUp.Select(s => s with { Elapsed = s.Elapsed - afterWarmUp[0].Elapsed })],
                "late-start" => [.. completed.Samples.Select(s => s with { Elapsed = s.Elapsed + TimeSpan.FromSeconds(30) })],
                "missing-tail" => [.. completed.Samples.Where(s => s.DistanceMetres <= 7400)],
                _ => [.. completed.Samples.Where(s => s.DistanceMetres <= 3500 || s.DistanceMetres >= 3600)],
            },
        };

        var review = Review(Plan(), week, recovery: Recovery(d => new PersonalRecovery(d, 54, true, 5)));
        var threshold = review.Sessions.Single(s => s.Date == date);

        review.Signals.RunsDone.ShouldBe(3);
        threshold.DoneKm.ShouldBe(9.4);
        threshold.WorkMinutesPlanned.ShouldBe(24);
        threshold.WorkMinutesAtPace.ShouldBeNull();
        review.Flags.ShouldNotContain(f => f.Contains("at work pace", StringComparison.Ordinal));
        review.Wins.ShouldNotContain(w => w.Contains("work pace held", StringComparison.Ordinal));
        review.EaseSignals.Count.ShouldBe(1);
        review.Verdict.ShouldBe(PersonalVerdict.Hold);
        review.Change.Kind.ShouldBe(CoachChangeKind.None);
    }

    /// <summary>The run with the watch paused for a while each time it reaches one of these distances.</summary>
    private static PersonalRun Paused(PersonalRun run, double seconds, params double[] atKm)
    {
        var samples = new List<ActivitySample>();
        var (paused, next) = (TimeSpan.Zero, 0);
        foreach (var sample in run.Samples)
        {
            samples.Add(sample with { Elapsed = sample.Elapsed + paused });
            if (next == atKm.Length || sample.DistanceMetres < atKm[next] * 1000) continue;
            paused += TimeSpan.FromSeconds(seconds);
            next++;
            samples.Add(sample with { Elapsed = sample.Elapsed + paused });
        }

        return run with { Samples = samples };
    }

    private static SessionOutcome ThresholdOf(PersonalRun run, out PersonalWeekReview review)
    {
        var week = AsPlanned().ToArray();
        week[0] = run;
        review = Review(Plan(), week, recovery: Recovery(d => new PersonalRecovery(d, 54, true, 5)));
        return review.Sessions.Single(s => s.Date == run.Date);
    }

    [Theory]
    [InlineData(20, 2.8, 4.7, 6.6)] // traffic lights in the middle of each rep
    [InlineData(200, 1.0)] // a stop in the warm-up
    public void A_paused_watch_does_not_hide_work_run_at_pace(double seconds, params double[] atKm)
    {
        var done = QualityDone(Week.AddDays(1));
        var unpaused = ThresholdOf(done, out _).WorkMinutesAtPace.ShouldNotBeNull();
        var threshold = ThresholdOf(Paused(done, seconds, atKm), out var review);

        threshold.WorkMinutesAtPace.ShouldNotBeNull().ShouldBe(unpaused, 1);
        review.Wins.ShouldContain(w => w.Contains("work pace held", StringComparison.Ordinal));
    }

    [Fact]
    public void Recoveries_stood_out_on_a_paused_watch_are_still_recoveries()
    {
        var run = Run(Week.AddDays(1), 100, (2, 420, 135), (1.6, 300, 176), (1.6, 300, 178), (1.6, 300, 180), (2, 420, 140));
        ThresholdOf(Paused(run, 120, 3.6, 5.2), out var review).WorkMinutesAtPace.ShouldNotBeNull().ShouldBeInRange(23, 25);
        review.Wins.ShouldContain(w => w.Contains("work pace held", StringComparison.Ordinal));
        review.Sessions.Single(s => s.Date == run.Date).Reps.ShouldBeNull();
    }

    [Fact]
    public void Recoveries_stood_out_leave_no_allowance_for_resting_inside_the_work_either()
    {
        var run = Run(Week.AddDays(1), 100, (2, 420, 135), (1.6, 300, 176), (1.6, 300, 178), (1.6, 300, 180), (2, 420, 140));
        // Both recoveries, and a stop of a minute in the middle of each rep.
        List<double> stops = [3.6, 5.2];
        var broken = Paused(Paused(run, 120, [.. stops]), 60, 2.8, 4.4, 6);
        ThresholdOf(broken, out _).WorkMinutesAtPace.ShouldBeNull();
    }

    [Fact]
    public void Some_of_the_work_lost_to_a_pause_is_left_unassessed()
    {
        // Two of three reps recorded and ten minutes paused: the third may have been run.
        var run = Run(Week.AddDays(1), 100, (2, 420, 135), (1.6, 300, 176), (1.6, 300, 178), (4, 420, 140));
        ThresholdOf(Paused(Paused(run, 120, 3.6), 600, 5.2), out var review).WorkMinutesAtPace.ShouldBeNull();
        review.EaseSignals.Count.ShouldBe(1);
    }

    [Fact]
    public void Work_broken_up_by_long_pauses_is_not_held_at_pace()
    {
        var threshold = ThresholdOf(Paused(QualityDone(Week.AddDays(1)), 200, 2.8, 4.7, 6.6), out var review);

        threshold.WorkMinutesAtPace.ShouldBeNull();
        review.Wins.ShouldNotContain(w => w.Contains("work pace held", StringComparison.Ordinal));
        review.Flags.ShouldNotContain(f => f.Contains("at work pace", StringComparison.Ordinal));
    }

    [Fact]
    public void Jogged_recoveries_leave_no_allowance_for_resting_inside_the_work()
    {
        // Every jog was run, and each rep was really four short ones with 40 seconds standing between them.
        ThresholdOf(Paused(QualityDone(Week.AddDays(1)), 40, 2.4, 2.8, 3.2, 4.3, 4.7, 5.1, 6.2, 6.6, 7), out var review).WorkMinutesAtPace.ShouldBeNull();
        review.Wins.ShouldNotContain(w => w.Contains("work pace held", StringComparison.Ordinal));
    }

    [Fact]
    public void Work_run_while_the_watch_was_still_paused_is_not_a_miss()
    {
        // The last rep and a half never reached the recording: one long pause where they were.
        var run = Run(Week.AddDays(1), 100, (2, 420, 135), (1.6, 300, 176), (0.3, 450, 150), (0.8, 300, 178), (4, 420, 140));
        ThresholdOf(Paused(run, 760, 4.7), out var review).WorkMinutesAtPace.ShouldBeNull();
        review.EaseSignals.Count.ShouldBe(1);
    }

    [Fact]
    public void A_race_on_the_way_run_slower_than_written_is_a_result_not_a_failed_session()
    {
        PrivatePrescription WithRace(bool? isEvent) => Plan() is var plan ? plan with
        {
            Sessions = [.. plan.Sessions.Select(s => s.Date == Week.AddDays(1) ? s with { Event = isEvent } : s)],
        } : null!;
        PersonalWeekReview After(bool? isEvent) => Review(WithRace(isEvent), [Run(Week.AddDays(1), 100, (9, 380, 160)), .. AsPlanned().Skip(1)]);

        After(null).EaseSignals.ShouldNotBeEmpty();
        After(true).EaseSignals.ShouldBeEmpty();
    }

    [Fact]
    public void A_slow_session_is_still_slow_with_a_pause_in_it()
    {
        ThresholdOf(Paused(Run(Week.AddDays(1), 100, (9, 380, 160)), 45, 4), out var review).WorkMinutesAtPace.ShouldBe(0);
        review.EaseSignals.Count.ShouldBe(2);
    }

    [Fact]
    public void A_fully_sampled_slow_run_cannot_stand_in_for_an_untraced_run_on_the_same_day()
    {
        var date = Week.AddDays(1);
        var week = AsPlanned().ToArray();
        week[0] = Run(date, 50, (5, 420, 145));
        var untraced = Run(date, 50, (4.4, 300, 176)) with { Samples = [] };

        var review = Review(Plan(), week.Append(untraced), recovery: Recovery(d => new PersonalRecovery(d, 54, true, 5)));
        var threshold = review.Sessions.Single(s => s.Date == date);

        review.Signals.RunsDone.ShouldBe(3);
        threshold.DoneKm.ShouldBe(9.4);
        threshold.WorkMinutesAtPace.ShouldBeNull();
        review.Flags.ShouldNotContain(f => f.Contains("at work pace", StringComparison.Ordinal));
        review.EaseSignals.Count.ShouldBe(1);
        review.Verdict.ShouldBe(PersonalVerdict.Hold);
        review.Change.Kind.ShouldBe(CoachChangeKind.None);
    }

    [Fact]
    public void Small_sampling_offsets_at_both_endpoints_still_allow_complete_slow_pace_evidence()
    {
        var date = Week.AddDays(1);
        var week = AsPlanned().ToArray();
        var slow = Run(date, 100, (9, 380, 160));
        // Ten-second recording intervals, starting and ending one five-second sample inside the summary.
        week[0] = slow with { Samples = [.. slow.Samples.Where((_, index) => index % 2 == 1)] };

        var review = Review(Plan(), week, recovery: Recovery(d => new PersonalRecovery(d, 54, true, 5)));

        review.Sessions.Single(s => s.Date == date).WorkMinutesAtPace.ShouldBe(0);
        review.EaseSignals.Count.ShouldBe(2);
        review.Flags.ShouldContain(f => f.Contains("at work pace", StringComparison.Ordinal));
        review.Verdict.ShouldBe(PersonalVerdict.Ease);
        review.Change.Kind.ShouldBe(CoachChangeKind.LighterWeek);
    }

    [Fact]
    public void A_time_trial_moves_the_quality_paces_part_way_at_most_eight_seconds_a_week()
    {
        var plan = Plan(thursday: d => d == Week.AddDays(3)
            ? new PrivateSession(Guid.NewGuid(), d, SessionType.Tempo, "Checkpoint: 5 km time trial", 9, PaceZone.Race,
                [Easy(2), new(StepKind.Run, 5, null, PaceZone.Race, 270, 320, "time trial", 1, []), Easy(1)])
            : null);
        var week = AsPlanned(load: 110).Append(Run(Week.AddDays(3), 120, (2, 420, 140), (5, 252, 185), (1, 420, 150)));

        var review = Review(plan, week);

        review.TimeTrial.ShouldNotBeNull().Metres.ShouldBe(5000);
        review.TimeTrial.Seconds.ShouldBeInRange(1255, 1265);
        review.Change.Kind.ShouldBe(CoachChangeKind.Paces);
        review.Change.PaceShiftSeconds.ShouldBe(PersonalCoach.MaxPaceShiftAfterTimeTrial);
    }

    [Fact]
    public void A_time_trial_never_changes_paces_inside_the_race_taper()
    {
        var race = Today.AddDays(10);
        var plan = Plan(race, thursday: d => d == Week.AddDays(3)
            ? new PrivateSession(Guid.NewGuid(), d, SessionType.Tempo, "Checkpoint: 5 km time trial", 9, PaceZone.Race,
                [Easy(2), new(StepKind.Run, 5, null, PaceZone.Race, 270, 320, "time trial", 1, []), Easy(1)])
            : null);
        var week = AsPlanned(load: 110).Append(Run(Week.AddDays(3), 120, (2, 420, 140), (5, 252, 185), (1, 420, 150)));
        var review = Review(plan, week, race: race);
        review.TimeTrial.ShouldNotBeNull();
        review.Change.ShouldBe(CoachChange.None);
    }

    [Fact]
    public void Nothing_changes_inside_the_last_two_weeks_before_the_race()
    {
        var race = Today.AddDays(10);
        var review = Review(Plan(race), AsPlanned(load: 300), recovery: Recovery(d => new PersonalRecovery(d, 54, true, 5)), race: race);

        review.Verdict.ShouldBe(PersonalVerdict.Ease);
        review.Change.ShouldBe(CoachChange.None);
    }

    [Fact]
    public void An_easy_run_done_a_day_later_still_counts_for_its_session()
    {
        var moved = new[] { QualityDone(Week.AddDays(1), 110), Run(Week.AddDays(3), 55, (6, 420, 140)), Run(Week.AddDays(6), 110, (12, 420, 145)) };
        var review = Review(Plan(), moved);

        review.Sessions.Single(s => s.Date == Week.AddDays(2)).DoneOn.ShouldBe(Week.AddDays(3));
        review.Signals.RunsDone.ShouldBe(3);
    }

    [Fact]
    public void A_lighter_week_shortens_only_easy_and_long_running_after_today_and_keeps_every_session_id()
    {
        var plan = Plan();
        var change = new CoachChange(CoachChangeKind.LighterWeek, Today, PersonalCoach.LightestWeek);

        var revised = PrescriptionRevision.Apply(plan, change, Today, new HashSet<DateOnly>());

        revised.Sessions.Select(s => s.Id).ShouldBe(plan.Sessions.Select(s => s.Id));
        revised.Sessions.Single(s => s.Date == Today.AddDays(2)).DistanceKm.ShouldBe(5.1, 0.001);
        revised.Sessions.Single(s => s.Date == Today.AddDays(6)).DistanceKm.ShouldBe(10.2, 0.001);
        PrescriptionRevision.Same(revised.Sessions.Single(s => s.Date == Today.AddDays(1)), plan.Sessions.Single(s => s.Date == Today.AddDays(1))).ShouldBeTrue();
        PrescriptionRevision.Same(revised.Sessions.Single(s => s.Date == Today.AddDays(9)), plan.Sessions.Single(s => s.Date == Today.AddDays(9))).ShouldBeTrue();
        Should.NotThrow(() => PrescriptionRevision.EnsureOnlyFutureChanged(plan, revised, Today));
    }

    [Fact]
    public void Lighter_than_fifteen_percent_is_refused()
    {
        Should.Throw<DomainException>(() => PrescriptionRevision.Apply(Plan(), new CoachChange(CoachChangeKind.LighterWeek, Today, 0.7), Today, new HashSet<DateOnly>()));
    }

    [Fact]
    public void Easy_instead_keeps_the_sessions_id_and_date_so_nothing_else_loses_track_of_it()
    {
        var plan = Plan();
        var tuesday = plan.Sessions.Single(s => s.Date == Today.AddDays(1));

        var revised = PrescriptionRevision.Apply(plan, new CoachChange(CoachChangeKind.EasyInstead, SessionId: tuesday.Id), Today, new HashSet<DateOnly>());

        var eased = revised.Sessions.Single(s => s.Id == tuesday.Id);
        eased.Date.ShouldBe(tuesday.Date);
        eased.Type.ShouldBe(SessionType.Easy);
        eased.TargetRpe.ShouldBe(3);
        PrivatePrescription.IsHard(eased).ShouldBeFalse();
    }

    [Fact]
    public void A_pace_shift_moves_quality_bands_and_the_words_that_quote_them_but_not_easy_paces()
    {
        var plan = Plan();

        var revised = PrescriptionRevision.Apply(plan, new CoachChange(CoachChangeKind.Paces, PaceShiftSeconds: 5), Today, new HashSet<DateOnly>());

        revised.Paces.Single(p => p.Zone == PaceZone.Race).ShouldBe(new PrivatePace(PaceZone.Race, 303, 308));
        revised.Paces.Single(p => p.Zone == PaceZone.Easy).ShouldBe(new PrivatePace(PaceZone.Easy, 395, 435));
        var race = revised.Sessions.Single(s => s.Type == SessionType.Race).Steps[0];
        race.FastestSecondsPerKm.ShouldBe(303);
        race.Effort.ShouldBe("goal half pace 5:03-5:08");
        // Sessions already run keep the paces they were run at.
        revised.Sessions.Single(s => s.Date == Week.AddDays(1)).Steps[1].Steps[0].FastestSecondsPerKm.ShouldBe(298);
        Should.NotThrow(() => PrescriptionRevision.EnsureOnlyFutureChanged(plan, revised, Today));
    }

    [Fact]
    public void A_revision_that_touches_today_or_earlier_is_refused()
    {
        var plan = Plan();
        var lastSunday = plan.Sessions.Single(s => s.Date == Week.AddDays(6));
        var edited = plan with { Sessions = [.. plan.Sessions.Select(s => s.Id == lastSunday.Id ? s with { Steps = [Easy(20, PaceZone.LongRun)] } : s)] };

        Should.Throw<DomainException>(() => PrescriptionRevision.EnsureOnlyFutureChanged(plan, edited, Today));
    }

    [Fact]
    public void The_coach_changes_a_saved_private_plan_in_place_once_a_week()
    {
        var plan = Plan();
        var saved = SavedPlan.CreatePrivate(Guid.NewGuid(), "Synthetic half", new SavedPlanInputs(null, "Synthetic half", 21.0975, Race,
            TimeSpan.FromMinutes(110), [DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Sunday], DayOfWeek.Sunday, 30, Experience.Regular, [], Week.AddDays(-28)), plan);
        var id = saved.Id;
        var change = new CoachChange(CoachChangeKind.LighterWeek, Today, PersonalCoach.LightestWeek, Summary: "Lighter");
        var revised = PrescriptionRevision.Apply(plan, change, Today, new HashSet<DateOnly>());

        saved.ReviseByCoach(revised, new PrescriptionChange(Week, DateTimeOffset.UnixEpoch, change.Kind, change.Summary, [], plan.Paces), Today);

        saved.Id.ShouldBe(id);
        saved.Prescription.ShouldBeSameAs(revised);
        saved.PrescriptionChanges.Count.ShouldBe(1);
        Should.Throw<DomainException>(() => saved.ReviseByCoach(revised, new PrescriptionChange(Week, DateTimeOffset.UnixEpoch, change.Kind, "", [], plan.Paces), Today));
    }

    [Fact]
    public void Daniels_vdot_matches_the_published_table()
    {
        Daniels.Vdot(5000, 24 * 60).ShouldBe(40.2, 0.1);
        (Daniels.RaceSeconds(Daniels.Vdot(5000, 24 * 60), 21097.5) / 60).ShouldBe(110.4, 0.3);
    }

    private static PersonalWeekReview SundayReview(PrivatePrescription plan, IEnumerable<PersonalRun> week, PersonalWeekReview? previous = null,
        List<PersonalRecovery>? recovery = null, IReadOnlyList<PersonalFeedback>? feedback = null) =>
        PersonalCoach.Review(new PersonalWeekInput(Week, Week.AddDays(6), Race, plan, [.. History(), .. week], recovery ?? Recovery(), Limits,
            new HashSet<DateOnly>(), previous)
        { Feedback = feedback ?? [] });

    [Fact]
    public void A_sunday_evening_review_only_suggests_and_targets_the_coming_week()
    {
        var plan = Plan();
        var review = SundayReview(plan, AsPlanned(load: 300), recovery: Recovery(d => new PersonalRecovery(d, 60, false, 5)));

        review.Verdict.ShouldBe(PersonalVerdict.Ease);
        review.Suggestion.ShouldBe(CoachSuggestionStatus.Pending);
        review.TargetWeek.ShouldBe(Week.AddDays(7));
        review.Change.Kind.ShouldBe(CoachChangeKind.EasyInstead);
        var eased = plan.Sessions.Single(s => s.Id == review.Change.SessionId);
        eased.Date.ShouldBe(Week.AddDays(8));                       // next Tuesday, not anything in the reviewed week
        review.Change.Summary.ShouldStartWith("Make ");
    }

    [Fact]
    public void Two_good_weeks_suggest_work_paces_three_seconds_quicker_but_not_twice_in_a_row()
    {
        var plan = Plan();
        var first = SundayReview(plan, AsPlanned(load: 80));
        first.Verdict.ShouldBe(PersonalVerdict.Progress);
        first.Change.Kind.ShouldBe(CoachChangeKind.None);           // one good week holds the written progression
        first.Suggestion.ShouldBe(CoachSuggestionStatus.None);

        var second = SundayReview(plan, AsPlanned(load: 80), previous: first);
        second.Change.Kind.ShouldBe(CoachChangeKind.Paces);
        second.Change.PaceShiftSeconds.ShouldBe(PersonalCoach.ProgressPaceStep);
        second.Suggestion.ShouldBe(CoachSuggestionStatus.Pending);

        SundayReview(plan, AsPlanned(load: 80), previous: second).Change.Kind.ShouldBe(CoachChangeKind.None);
    }

    [Fact]
    public void A_week_shared_by_two_plans_is_read_in_full_but_never_earns_quicker_paces_on_the_new_one()
    {
        var old = Plan();
        var next = old with { Sessions = [.. old.Sessions.Where(s => s.Date > Week.AddDays(6))] };
        var good = SundayReview(old, AsPlanned(load: 80));
        PersonalWeekInput Input(bool changed) => new(Week, Week.AddDays(6), Race, next, [.. History(), .. AsPlanned(load: 80)], Recovery(), Limits,
            new HashSet<DateOnly>(), good)
        { PastSessions = [.. old.Sessions.Where(s => s.Date <= Week.AddDays(6))], PlanChanged = changed };

        var review = PersonalCoach.Review(Input(changed: true));
        review.Verdict.ShouldBe(PersonalVerdict.Progress);
        review.Signals.RunsDone.ShouldBe(3);
        review.Change.Kind.ShouldBe(CoachChangeKind.None);
        PersonalCoach.ForDisplay(review, next).Signals.RunsMatched.ShouldBe(3);   // reading it later with the new plan keeps the matches
        PersonalCoach.Review(Input(changed: false)).Change.Kind.ShouldBe(CoachChangeKind.Paces);
    }

    [Fact]
    public void Rating_on_pace_work_as_easier_than_planned_earns_the_pace_step_after_one_week()
    {
        var review = SundayReview(Plan(), AsPlanned(load: 80), feedback: [new PersonalFeedback(Week.AddDays(1), 5, false)]);

        review.Change.Kind.ShouldBe(CoachChangeKind.Paces);
        review.Wins.ShouldContain(w => w.Contains("rated it easier", StringComparison.Ordinal));
    }

    [Fact]
    public void Reported_pain_eases_the_coming_week_even_when_the_watch_says_it_went_well()
    {
        var review = SundayReview(Plan(), AsPlanned(load: 80), feedback: [new PersonalFeedback(Week.AddDays(2), 3, true)]);

        review.Verdict.ShouldBe(PersonalVerdict.Ease);
        review.EaseSignals.ShouldContain(e => e.StartsWith("Pain reported on Wed 4 Nov", StringComparison.Ordinal));
        review.Change.Kind.ShouldBe(CoachChangeKind.EasyInstead);
    }

    [Fact]
    public void Repeated_high_effort_counts_without_a_watch_miss_but_does_not_ease_a_week_by_itself()
    {
        var harder = new[] { new PersonalFeedback(Week.AddDays(2), 6, false), new PersonalFeedback(Week.AddDays(6), 7, false) };

        var first = SundayReview(Plan(), AsPlanned(load: 80), feedback: harder);
        first.EaseSignals.ShouldContain("Effort: 2 runs felt harder than planned.");
        first.Verdict.ShouldBe(PersonalVerdict.Hold);
        first.Change.Kind.ShouldBe(CoachChangeKind.None);
        var repeated = SundayReview(Plan(), AsPlanned(load: 80), previous: first, feedback: harder);
        repeated.Verdict.ShouldBe(PersonalVerdict.Ease);
        repeated.Suggestion.ShouldBe(CoachSuggestionStatus.Pending);
        var agreed = SundayReview(Plan(), [QualityDone(Week.AddDays(1), 80), Run(Week.AddDays(2), 40, (6, 420, 170)), Run(Week.AddDays(6), 80, (12, 420, 170))], feedback: harder);
        agreed.EaseSignals.ShouldContain("Effort: 2 runs felt harder than planned.");
        SundayReview(Plan(), AsPlanned(load: 80), feedback: []).Verdict.ShouldBe(PersonalVerdict.Progress);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_on_pace_session_rated_too_hard_holds_progression_even_after_a_good_week(bool missingWatchPace)
    {
        var plan = Plan();
        var good = SundayReview(plan, AsPlanned(load: 80));
        var runs = AsPlanned(load: 80).Select(r => missingWatchPace && r.Date == Week.AddDays(1)
            ? r with { Samples = [] } : r).ToList();
        var review = SundayReview(plan, runs, previous: good,
            feedback: [new PersonalFeedback(Week.AddDays(1), 10, false, SessionType.CruiseIntervals)]);

        review.Verdict.ShouldBe(PersonalVerdict.Hold);
        review.Change.Kind.ShouldBe(CoachChangeKind.None);
        review.Suggestion.ShouldBe(CoachSuggestionStatus.None);
        review.EaseSignals.ShouldBeEmpty();
        review.Flags.ShouldContain(f => f.Contains("felt 10/10 against 8/10 planned", StringComparison.Ordinal));
        if (!missingWatchPace) review.Wins.ShouldContain(w => w.Contains("work pace held", StringComparison.Ordinal));
    }

    [Fact]
    public void Effort_feedback_keeps_the_reviewed_date_without_repeating_relative_workout_labels()
    {
        var original = Plan();
        var plan = new PrivatePrescription(1, [.. original.Sessions.Select(s => s.Date == Week.AddDays(1)
            ? s with { Title = "Today: Threshold reps" } : s)], original.Paces);
        var review = SundayReview(plan, AsPlanned(load: 80), feedback: [new PersonalFeedback(Week.AddDays(1), 10, false)]);
        var flag = review.Flags.Single(f => f.StartsWith("Effort on", StringComparison.Ordinal));
        flag.ShouldContain("Tue 3 Nov");
        flag.ShouldContain("Threshold reps");
        flag.ShouldNotContain("Today");
    }

    [Fact]
    public void Expected_hard_effort_and_missing_ratings_do_not_block_supported_progression()
    {
        var plan = Plan();
        var good = SundayReview(plan, AsPlanned(load: 80));
        foreach (var effort in new int?[] { null, 8 })
        {
            var review = SundayReview(plan, AsPlanned(load: 80), previous: good,
                feedback: [new PersonalFeedback(Week.AddDays(1), effort, false, SessionType.CruiseIntervals)]);
            review.Change.PaceShiftSeconds.ShouldBe(PersonalCoach.ProgressPaceStep);
            review.Suggestion.ShouldBe(CoachSuggestionStatus.Pending);
            review.Flags.ShouldNotContain(f => f.StartsWith("Effort on", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Gym_ratings_cannot_be_mistaken_for_the_run_on_the_same_day()
    {
        var plan = Plan();
        var feedback = new[] { new PersonalFeedback(Week.AddDays(1), 10, false, SessionType.Strength) };
        var review = SundayReview(plan, AsPlanned(load: 80), feedback: feedback);
        review.Flags.ShouldNotContain(f => f.StartsWith("Effort on", StringComparison.Ordinal));
        PersonalCoach.FeedbackBlocksProgression(plan, feedback).ShouldBeFalse();
    }

    [Fact]
    public void A_faster_time_trial_cannot_override_reported_excessive_effort()
    {
        var plan = Plan(thursday: d => d == Week.AddDays(3)
            ? new PrivateSession(Guid.NewGuid(), d, SessionType.Tempo, "Checkpoint: 5 km time trial", 9, PaceZone.Race,
                [Easy(2), new(StepKind.Run, 5, null, PaceZone.Race, 270, 320, "time trial", 1, []), Easy(1)])
            : null);
        var runs = AsPlanned(load: 80).Append(Run(Week.AddDays(3), 80, (2, 420, 140), (5, 252, 185), (1, 420, 150)));
        var review = SundayReview(plan, runs, feedback: [new PersonalFeedback(Week.AddDays(1), 10, false)]);

        review.TimeTrial.ShouldNotBeNull();
        review.Verdict.ShouldBe(PersonalVerdict.Hold);
        review.Change.Kind.ShouldBe(CoachChangeKind.None);
    }

    [Fact]
    public void Nothing_is_suggested_for_a_week_inside_the_taper()
    {
        var review = PersonalCoach.Review(new PersonalWeekInput(Week, Week.AddDays(6), Week.AddDays(7 + PersonalCoach.TaperDays - 1),
            Plan(raceDate: Week.AddDays(7 + PersonalCoach.TaperDays - 1)), [.. History(), .. AsPlanned(load: 300)],
            Recovery(d => new PersonalRecovery(d, 60, false, 5)), Limits, new HashSet<DateOnly>(), null));

        review.Verdict.ShouldBe(PersonalVerdict.Ease);
        review.Change.Kind.ShouldBe(CoachChangeKind.None);
        review.Suggestion.ShouldBe(CoachSuggestionStatus.None);
    }

    [Fact]
    public void A_time_trial_predicts_the_plans_own_race_distance()
    {
        var plan = Plan(thursday: d => d == Week.AddDays(3)
            ? new PrivateSession(Guid.NewGuid(), d, SessionType.Tempo, "Checkpoint: 5 km time trial", 9, PaceZone.Race,
                [Easy(2), new(StepKind.Run, 5, null, PaceZone.Race, 270, 320, "time trial", 1, []), Easy(1)])
            : null);
        var review = PersonalCoach.Review(new PersonalWeekInput(Week, Week.AddDays(6), Race, plan,
            [.. History(), .. AsPlanned(load: 80), Run(Week.AddDays(3), 100, (2, 420, 140), (5, 288, 185), (1, 420, 150))],
            Recovery(), Limits, new HashSet<DateOnly>(), null)
        { RaceKm = 42.195 });

        var trial = review.TimeTrial.ShouldNotBeNull();
        trial.RaceKm.ShouldBe(42.195);
        trial.PredictedRaceSeconds.ShouldNotBeNull().ShouldBeGreaterThan(2 * trial.PredictedHalfSeconds);
    }

    [Fact]
    public void In_a_marathon_plan_a_time_trial_moves_tempo_and_intervals_only_as_far_as_the_target_needs()
    {
        var plan = Plan(thursday: d => d == Week.AddDays(3)
            ? new PrivateSession(Guid.NewGuid(), d, SessionType.Tempo, "5 km time trial", 8, PaceZone.Race,
                [Easy(2), new(StepKind.Run, 5, null, PaceZone.Race, 270, 320, "time trial", 1, []), Easy(1)])
            : null);
        var tempo = plan.Paces.Single(p => p.Zone == PaceZone.Tempo);
        var middle = (tempo.FastestSecondsPerKm + tempo.SlowestSecondsPerKm) / 2;
        // The target whose tempo pace is so many seconds quicker than the plan's.
        TimeSpan Needing(double faster) => TimeSpan.FromSeconds(Enumerable.Range(7200, 18000).First(s => GoalTraining.TempoPace(s) >= middle - faster));
        PersonalWeekReview Read(TimeSpan goal, params PersonalFeedback[] feedback) => PersonalCoach.Review(new PersonalWeekInput(Week, Week.AddDays(6), Race, plan,
            [.. History(), .. AsPlanned(load: 80), Run(Week.AddDays(3), 80, (2, 420, 140), (5, 230, 185), (1, 420, 150))],
            Recovery(), Limits, new HashSet<DateOnly>(), null)
        { RaceKm = 42.195, Goal = goal, Feedback = feedback });

        Read(Needing(30)).Change.PaceShiftSeconds.ShouldBe(8);
        var some = Read(Needing(3)).Change;
        some.PaceShiftSeconds.ShouldBe(3);
        some.Summary.ShouldContain("tempo and interval paces");
        some.Summary.ShouldNotContain("race pace");
        // All out is how a time trial should feel. Being ill is another matter.
        Read(Needing(30), new PersonalFeedback(Week.AddDays(3), 10, false)).Change.PaceShiftSeconds.ShouldBe(8);
        Read(Needing(30), new PersonalFeedback(Week.AddDays(3), 10, false) { Ill = true }).Change.Kind.ShouldNotBe(CoachChangeKind.Paces);
        Read(Needing(30), new PersonalFeedback(Week.AddDays(3), 9, false) { Niggle = true }).Change.Kind.ShouldNotBe(CoachChangeKind.Paces);
        // A target that needs less than the plan's tempo asks for no change. It doesn't turn a fast trial into a slow one.
        Read(Needing(-20)).Change.Kind.ShouldNotBe(CoachChangeKind.Paces);
    }

    [Fact]
    public void An_easy_or_unfinished_run_on_the_day_is_not_the_time_trial()
    {
        var plan = Plan(thursday: d => d == Week.AddDays(3)
            ? new PrivateSession(Guid.NewGuid(), d, SessionType.Tempo, "5 km time trial", 8, PaceZone.Race,
                [Easy(2), new(StepKind.Run, 5, null, PaceZone.Race, 270, 320, "time trial", 1, []), Easy(1)])
            : null);
        PersonalWeekReview Read(double pace, bool trainingOnly = false, params PersonalFeedback[] feedback) => PersonalCoach.Review(new PersonalWeekInput(Week, Week.AddDays(6), Race, plan,
            [.. History(), .. AsPlanned(load: 80), Run(Week.AddDays(3), 80, (2, 420, 140), (5, pace, 185), (1, 420, 150))],
            Recovery(), Limits, new HashSet<DateOnly>(), null)
        { RaceKm = 42.195, Goal = TimeSpan.FromHours(4), Feedback = feedback, TrainingOnlyDays = trainingOnly ? new HashSet<DateOnly> { Week.AddDays(3) } : new HashSet<DateOnly>() });

        Read(300).TimeTrial.ShouldNotBeNull();
        Read(425).TimeTrial.ShouldBeNull();
        Read(300, trainingOnly: true).TimeTrial.ShouldBeNull();
        Read(300, false, new PersonalFeedback(Week.AddDays(3), null, false) { NotAsPlanned = true }).TimeTrial.ShouldBeNull();
    }

    [Fact]
    public void A_suggestion_is_answered_once()
    {
        var week = PersonalCoachWeek.Claim(Guid.NewGuid(), Week, DateTimeOffset.UnixEpoch);
        week.Complete(Guid.NewGuid(), SundayReview(Plan(), AsPlanned(load: 80), feedback: [new PersonalFeedback(Week.AddDays(1), 5, false)]), DateTimeOffset.UnixEpoch);

        week.Answer(accept: false, DateTimeOffset.UnixEpoch.AddHours(1));

        week.Review!.Suggestion.ShouldBe(CoachSuggestionStatus.Declined);
        Should.Throw<DomainException>(() => week.Answer(accept: true, DateTimeOffset.UnixEpoch.AddHours(2)));
    }
}
