using Shouldly;
using StartLine.Domain.Activities;
using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Coaching;

/// <summary>The private coach's read of late-run durability, on synthetic traces only.</summary>
public class WatchDurabilityTests
{
    private static readonly DateOnly Monday = new(2027, 1, 11);

    /// <summary>A run in stretches of (share of the distance, metres a second, heart rate).</summary>
    private static PersonalRun Trace(int weeksAgo, double km, params (double Share, double Speed, int HeartRate)[] parts)
    {
        var samples = new List<ActivitySample> { new(TimeSpan.Zero, 0, HeartRate: 140) };
        double at = 0, metres = 0;
        foreach (var (share, speed, heartRate) in parts)
            for (var end = metres + share * km * 1000; metres < end - 0.01;)
            {
                metres = Math.Min(end, metres + speed * 5);
                at += 5;
                samples.Add(new(TimeSpan.FromSeconds(at), metres, HeartRate: heartRate));
            }

        return new(Sunday(weeksAgo), km, 100, samples);
    }

    private static DateOnly Sunday(int weeksAgo) => Monday.AddDays((-7 * weeksAgo) + 6);

    private static PersonalRun Steady(int weeksAgo, double km) => Trace(weeksAgo, km, (1, 2.5, 140));

    /// <summary>Holds its pace until the last third, which is 8% slower at the same heart rate per metre.</summary>
    private static PersonalRun Fades(int weeksAgo, double km) => Trace(weeksAgo, km, (2 / 3d, 2.5, 140), (1 / 3d, 2.3, 129));

    /// <summary>Walks a kilometre after every three, at an even average, so neither drift nor fade shows it.</summary>
    private static PersonalRun RunWalk(int weeksAgo, double km) =>
        Trace(weeksAgo, km, [.. Enumerable.Range(0, 8).SelectMany(_ => new[] { (0.09375, 2.6, 140), (0.03125, 1.4, 110) })]);

    private static PrivateSession Planned(int weeksAgo, SessionType type, double km) =>
        new(Guid.NewGuid(), Sunday(weeksAgo), type, "Long run", 4, PaceZone.LongRun, [new PrivateStep(StepKind.Run, km, null, PaceZone.LongRun, 390, 420, null, 1, [])]);

    private static WatchDurabilityRead Read(IReadOnlyList<PersonalRun> runs, IEnumerable<PrivateSession>? planned = null, double raceKm = 42.195,
        IReadOnlyList<PersonalFeedback>? feedback = null)
    {
        var race = new PrivateSession(Guid.NewGuid(), new(2027, 3, 21), SessionType.Race, "Race", 9, PaceZone.Race,
            [new PrivateStep(StepKind.Run, raceKm, null, PaceZone.Race, 340, 345, null, 1, [])]);
        return WatchDurability.Read(new(Monday.AddDays(-1), Monday, new(1, [.. planned ?? [], race], [new(PaceZone.Easy, 390, 450)]),
            [], runs, [], feedback ?? [], new HashSet<DateOnly>(), 14400));
    }

    [Fact]
    public void One_comfortable_run_is_not_marathon_durability()
    {
        Read([Steady(1, 15)]).Status.ShouldBe(EnduranceStatus.Building);
        Read([Steady(1, 26)]).Status.ShouldBe(EnduranceStatus.Building);
        Read([Steady(2, 20), Steady(1, 22)]).Status.ShouldBe(EnduranceStatus.Building);
        Read([Steady(2, 24), Steady(1, 26)]).Status.ShouldBe(EnduranceStatus.Durable);
        // The distance that counts follows the race.
        Read([Steady(2, 12), Steady(1, 14)], raceKm: 21.0975).Status.ShouldBe(EnduranceStatus.Durable);
    }

    [Fact]
    public void Two_of_the_last_three_falling_apart_is_fading_and_so_is_the_longest()
    {
        Read([Fades(3, 24), Steady(2, 26), Fades(1, 22)]).Status.ShouldBe(EnduranceStatus.Fading);
        Read([Steady(3, 22), Fades(2, 26), Steady(1, 22)]).Status.ShouldBe(EnduranceStatus.Fading);
        // One shorter bad day isn't fading, but it isn't durable yet either.
        Read([Steady(3, 26), Steady(2, 26), Fades(1, 20)]).Status.ShouldBe(EnduranceStatus.Building);
    }

    [Fact]
    public void Walk_breaks_count_even_when_drift_and_pace_look_even()
    {
        var run = RunWalk(1, 26);

        WeeklyAssessments.Decoupling(run).ShouldNotBeNull().ShouldBeLessThan(WeeklyAssessments.DecouplingFading);
        WatchDurability.LateFade(run).ShouldNotBeNull().ShouldBeLessThan(Durability.FadedPercent / 100);
        WatchDurability.Walked(run, new(1, [], [new(PaceZone.Easy, 390, 450)])).ShouldNotBeNull().ShouldBeGreaterThan(WatchDurability.WalkedShare);
        Read([Steady(2, 24), run]).Status.ShouldBe(EnduranceStatus.Fading);
    }

    [Fact]
    public void A_planned_change_of_pace_is_not_a_fade()
    {
        PersonalRun[] runs = [Fades(2, 24), Fades(1, 26)];

        Read(runs, [Planned(2, SessionType.LongRun, 24), Planned(1, SessionType.LongRun, 26)]).Status.ShouldBe(EnduranceStatus.Fading);
        Read(runs, [Planned(2, SessionType.LongRunRacePace, 24), Planned(1, SessionType.LongRunRacePace, 26)]).Status.ShouldBe(EnduranceStatus.Durable);
    }

    [Fact]
    public void A_run_cut_short_or_harder_than_planned_does_not_show_durability()
    {
        PersonalRun[] runs = [Steady(2, 26), Steady(1, 20)];
        Read(runs, [Planned(2, SessionType.LongRun, 26), Planned(1, SessionType.LongRun, 26)]).Status.ShouldBe(EnduranceStatus.Building);

        PrivateSession[] planned = [Planned(2, SessionType.LongRun, 24), Planned(1, SessionType.LongRun, 26)];
        Read([Steady(2, 24), Steady(1, 26)], planned, feedback: [new(Sunday(1), 7, false, SessionType.LongRun)]).Status.ShouldBe(EnduranceStatus.Fading);
    }

    [Fact]
    public void Missing_or_partial_traces_never_claim_durability()
    {
        Read([]).Status.ShouldBe(EnduranceStatus.Building);
        var full = Steady(1, 26);
        var partial = full with { Samples = [.. full.Samples.Take(full.Samples.Count / 2)] };
        WatchDurability.LateFade(partial).ShouldBeNull();
        PrivateSession[] planned = [Planned(2, SessionType.LongRun, 26), Planned(1, SessionType.LongRun, 26)];
        Read([full with { Date = Sunday(2), Samples = [] }, full with { Samples = [] }], planned).Status.ShouldBe(EnduranceStatus.Building);
    }
}
