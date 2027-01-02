using Shouldly;
using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Coaching;

public class RepAnalysisTests
{
    private static readonly IReadOnlyList<PrivateStep> SixByThree =
    [
        new(StepKind.WarmUp, 2, null, PaceZone.Easy, 360, 400, "easy", 1, []),
        new(StepKind.Repeat, null, null, null, null, null, null, 6,
        [
            new(StepKind.Run, null, 180, PaceZone.Interval, 285, 295, "hard", 1, []),
            new(StepKind.Recover, null, 120, PaceZone.Recovery, 400, 440, "jog", 1, []),
        ]),
        new(StepKind.CoolDown, 2, null, PaceZone.Easy, 360, 400, "easy", 1, []),
    ];

    /// <summary>A synthetic trace: warm-up, six 3-minute reps at the given paces with 2-minute jogs, cool-down. 2-second samples.</summary>
    private static List<ActivitySample> Trace(params double[] repPaces)
    {
        var samples = new List<ActivitySample>();
        double t = 0, m = 0;
        void Run(double seconds, double pace)
        {
            for (var s = 0; s < seconds; s += 2)
            {
                samples.Add(new ActivitySample(TimeSpan.FromSeconds(t), m, HeartRate: 150));
                t += 2;
                m += 2 * 1000 / pace;
            }
        }

        Run(720, 375);
        foreach (var pace in repPaces) { Run(180, pace); Run(120, 420); }
        Run(720, 375);
        samples.Add(new ActivitySample(TimeSpan.FromSeconds(t), m, HeartRate: 150));
        return samples;
    }

    [Fact]
    public void Even_reps_are_found_one_by_one_without_the_warm_up_or_cool_down()
    {
        var read = RepAnalysis.Read(Trace(290, 291, 289, 290, 292, 290), SixByThree).ShouldNotBeNull();

        read.Planned.ShouldBe(6);
        read.Found.ShouldBe(6);
        read.SpreadSeconds.ShouldNotBeNull().ShouldBeLessThan(5);
        read.RecoverySeconds.ShouldNotBeNull().ShouldBeInRange(110, 135);
        read.PlannedRecoverySeconds.ShouldBe(120);
        read.Repeatable.ShouldBeTrue();
    }

    [Fact]
    public void Recoveries_stood_out_on_a_paused_watch_read_like_jogged_ones()
    {
        var jogged = Trace(290, 291, 289, 290, 292, 290);
        var start = jogged[0].Elapsed;
        // Each 120-second jog becomes a 120-second pause: the time passes and the distance stays where the rep ended.
        List<ActivitySample> paused = [];
        double skipped = 0;
        for (var i = 0; i < jogged.Count; i++)
        {
            var t = (jogged[i].Elapsed - start).TotalSeconds - 720;
            if (t is > 0 and < 1800 && t % 300 > 180)
            {
                skipped += jogged[i].DistanceMetres - jogged[i - 1].DistanceMetres;
                continue;
            }

            if (i > 0 && t is > 0 and <= 1800 && t % 300 == 0) skipped += jogged[i].DistanceMetres - jogged[i - 1].DistanceMetres;
            paused.Add(jogged[i] with { DistanceMetres = jogged[i].DistanceMetres - skipped });
        }

        var read = RepAnalysis.Read(paused, SixByThree).ShouldNotBeNull();
        read.Found.ShouldBe(6);
        read.Repeatable.ShouldBeTrue();
        read.RecoverySeconds.ShouldNotBeNull().ShouldBeInRange(115, 130);
    }

    [Fact]
    public void Fading_reps_are_not_repeatable()
    {
        var read = RepAnalysis.Read(Trace(288, 290, 293, 296, 299, 302), SixByThree).ShouldNotBeNull();

        read.FadeSeconds.ShouldNotBeNull().ShouldBeGreaterThan(RepRead.RepeatableFade);
        read.Repeatable.ShouldBeFalse();
    }

    [Fact]
    public void Missing_reps_are_counted_as_missing()
    {
        var read = RepAnalysis.Read(Trace(290, 290, 290), SixByThree).ShouldNotBeNull();
        read.Found.ShouldBe(3);
        read.Repeatable.ShouldBeFalse();
        RepAnalysis.Read(Trace(290), [SixByThree[0]]).ShouldBeNull();
    }

    [Fact]
    public void Time_trials_are_flagged_explicitly_and_old_plans_fall_back_to_the_title()
    {
        var run = new PrivateSession(Guid.NewGuid(), new DateOnly(2027, 1, 14), SessionType.Tempo, "Thursday benchmark", 9, PaceZone.Race,
            [new PrivateStep(StepKind.Run, 10, null, PaceZone.Race, 300, 310, "all out", 1, [])]);

        run.IsTimeTrial.ShouldBeFalse();
        (run with { TimeTrial = true }).IsTimeTrial.ShouldBeTrue();
        (run with { Title = "10 km time trial" }).IsTimeTrial.ShouldBeTrue();
        (run with { Title = "10 km time trial", TimeTrial = false }).IsTimeTrial.ShouldBeFalse();
    }

    [Fact]
    public void A_time_trial_keeps_the_session_distance_and_needs_room_for_a_warm_up()
    {
        var paces = new[] { new PrivatePace(PaceZone.Easy, 370, 400), new PrivatePace(PaceZone.Tempo, 320, 330), new PrivatePace(PaceZone.Interval, 290, 300) };
        var tempo = new PrivateSession(Guid.NewGuid(), new DateOnly(2027, 1, 14), SessionType.Tempo, "Threshold", 7, PaceZone.Tempo,
            [new PrivateStep(StepKind.Run, 13, null, PaceZone.Tempo, 320, 330, "threshold", 1, [])]);
        var trial = WeeklyOperations.AsTimeTrial(tempo, paces);

        trial.DistanceKm.ShouldBe(13);
        trial.IsTimeTrial.ShouldBeTrue();
        trial.Steps[1].ShouldBe(trial.Steps[1] with { DistanceKm = 10, Zone = PaceZone.Race, FastestSecondsPerKm = 300, SlowestSecondsPerKm = 320 });
        Should.Throw<DomainException>(() => WeeklyOperations.AsTimeTrial(tempo with { Steps = [tempo.Steps[0] with { DistanceKm = 11 }] }, paces));
        Should.Throw<DomainException>(() => WeeklyOperations.AsTimeTrial(tempo with { Type = SessionType.Easy }, paces));
    }
}
