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
    public void Lighter_legs_cut_sets_as_well_as_time_and_only_ever_down()
    {
        var gym = new PrivateSession(Guid.NewGuid(), new DateOnly(2027, 1, 16), SessionType.Strength, "Lower body", 6, null, [],
            Gym: GymClass.Lower, DurationMinutes: 40, Sets: 8);
        var lighter = WeeklyOperations.ReduceLowerBody(gym);

        lighter.Sets.ShouldBe(6);
        lighter.DurationMinutes.ShouldBe(30);
        WeeklyProposalRules.IsGymReduction(gym, lighter).ShouldBeTrue();
        WeeklyProposalRules.IsGymReduction(gym, lighter with { Sets = 9 }).ShouldBeFalse();
        Should.Throw<DomainException>(() => WeeklyOperations.ReduceLowerBody(gym with { Gym = GymClass.Upper }));
    }
}
