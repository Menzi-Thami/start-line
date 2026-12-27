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

    /// <summary>Walks a kilometre after every three, at an even average, so heart-rate drift doesn't show it.</summary>
    private static PersonalRun RunWalk(int weeksAgo, double km) =>
        Trace(weeksAgo, km, [.. Enumerable.Range(0, 8).SelectMany(_ => new[] { (0.09375, 2.6, 140), (0.03125, 1.4, 110) })]);

    private static PrivateSession Planned(int weeksAgo, SessionType type, double km) =>
        new(Guid.NewGuid(), Sunday(weeksAgo), type, "Long run", 4, PaceZone.LongRun, [new PrivateStep(StepKind.Run, km, null, PaceZone.LongRun, 390, 420, null, 1, [])]);

    private static WatchDurabilityRead Read(IReadOnlyList<PersonalRun> runs, IEnumerable<PrivateSession>? planned = null, double raceKm = 42.195,
        IReadOnlyList<PersonalFeedback>? feedback = null)
    {
        var race = new PrivateSession(Guid.NewGuid(), new(2027, 3, 21), SessionType.Race, "Race", 9, PaceZone.Race,
            [new PrivateStep(StepKind.Run, raceKm, null, PaceZone.Race, 340, 345, null, 1, [])]);
        return WatchDurability.Read(new(Monday.AddDays(-1), Monday, new(1, [.. planned ?? [], race], [new(PaceZone.Easy, 390, 450), new(PaceZone.Tempo, 310, 325)]),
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
    public void Even_walk_breaks_are_neither_fading_nor_proof_but_walking_late_is_fading()
    {
        var plan = new PrivatePrescription(1, [], [new(PaceZone.Easy, 390, 450)]);
        var even = RunWalk(1, 26);
        WeeklyAssessments.Decoupling(even).ShouldNotBeNull().ShouldBeLessThan(WeeklyAssessments.DecouplingFading);
        var walked = WatchDurability.Walked(even, plan).ShouldNotBeNull();
        (walked.First + walked.Second).ShouldBeGreaterThan(WatchDurability.WalkedShare);
        Read([Steady(2, 24), even]).Status.ShouldBe(EnduranceStatus.Building);

        Read([Steady(2, 24), Trace(1, 26, (0.8, 2.5, 140), (0.2, 1.4, 110))]).Status.ShouldBe(EnduranceStatus.Fading);
    }

    [Fact]
    public void Water_stops_and_steep_climbs_are_not_walking()
    {
        var plan = new PrivatePrescription(1, [], [new(PaceZone.Easy, 390, 450)]);
        // Thirty walks of about 45 seconds.
        var stops = Trace(1, 26, [.. Enumerable.Range(0, 30).SelectMany(_ => new[] { (0.031, 2.6, 140), (0.0023333, 1.35, 120) })]);
        WatchDurability.Walked(stops, plan).ShouldBe((0, 0));

        var late = Trace(1, 26, (0.8, 2.5, 140), (0.2, 1.4, 110));
        var hill = late with { Samples = [.. late.Samples.Select(s => s with { AltitudeMetres = Math.Max(0, s.DistanceMetres - 20800) * 0.08 })] };
        WatchDurability.Walked(late, plan).ShouldNotBeNull().Second.ShouldBeGreaterThan(WatchDurability.WalkedShare);
        WatchDurability.Walked(hill, plan).ShouldBe((0, 0));
    }

    /// <summary>A long run with its last part at race pace (5:40-5:45/km).</summary>
    private static PrivateSession RacePaceFinish(int weeksAgo, double easyKm, double raceKm, SessionType type = SessionType.LongRunRacePace) =>
        Planned(weeksAgo, type, easyKm) with
        {
            Steps = [new(StepKind.Run, easyKm, null, PaceZone.LongRun, 390, 420, null, 1, []), new(StepKind.Run, raceKm, null, PaceZone.Race, 340, 345, null, 1, [])],
        };

    [Fact]
    public void A_race_pace_long_run_is_judged_by_its_planned_stretches()
    {
        PrivateSession[] planned = [RacePaceFinish(2, 18, 6), RacePaceFinish(1, 20, 6, SessionType.LongRunFastFinish)];
        PersonalRun Run(int weeksAgo, double km, double finishSpeed, double lastSpeed) =>
            Trace(weeksAgo, km, ((km - 6) / km, 2.5, 140), (4 / km, finishSpeed, 165), (2 / km, lastSpeed, 172));

        // Speeding up on purpose raises heart rate and changes pace: held is held.
        Read([Run(2, 24, 2.93, 2.93), Run(1, 26, 2.93, 2.93)], planned).Status.ShouldBe(EnduranceStatus.Durable);
        // Never reaching the pace, or losing it at the end, is what the check is for.
        Read([Run(2, 24, 2.5, 2.5), Run(1, 26, 2.93, 2.6)], planned).Status.ShouldBe(EnduranceStatus.Fading);
        // Once isn't a pattern, but it isn't proof either. Nor is a pace only just missed.
        Read([Run(2, 24, 2.93, 2.93), Run(1, 26, 2.93, 2.6)], planned).Status.ShouldBe(EnduranceStatus.Building);
        Read([Run(2, 24, 2.93, 2.93), Run(1, 26, 2.81, 2.81)], planned).Status.ShouldBe(EnduranceStatus.Building);
    }

    [Fact]
    public void Repeats_progressions_and_unpaced_steps_are_read_from_the_plan()
    {
        PrivateStep Leg(double km, PaceZone zone, double? fast, double? slow, StepKind kind = StepKind.Run) => new(kind, km, null, zone, fast, slow, fast is null ? "by feel" : null, 1, []);
        WatchDurability.FasterSegments([Leg(3, PaceZone.LongRun, 420, 450), new(StepKind.Repeat, null, null, null, null, null, null, 2,
                [Leg(3, PaceZone.Race, 335, 340), Leg(1, PaceZone.LongRun, 420, 450, StepKind.Recover)])])
            .ShouldBe([(3000, 6000, 340), (7000, 10000, 340)]);
        WatchDurability.FasterSegments([Leg(10, PaceZone.LongRun, 420, 450), Leg(5, PaceZone.LongRun, 390, 410)]).ShouldBe([(10000, 15000, 410)]);

        // By feel can't be checked against a pace, so it neither proves nor fails anything.
        PrivateSession Unpaced(int weeksAgo, double km) => Planned(weeksAgo, SessionType.LongRunFastFinish, km) with { Steps = [Leg(km, PaceZone.LongRun, null, null)] };
        Read([Fades(2, 24), Fades(1, 26)], [Unpaced(2, 24), Unpaced(1, 26)]).Status.ShouldBe(EnduranceStatus.Building);
    }

    [Fact]
    public void Tempo_interval_and_4x4_sessions_are_never_read_as_long_runs()
    {
        // 2 km easy, 4 x 4 minutes hard with slow jogs, then a long cool-down: over 75 minutes, drifting and slowing.
        var fourByFour = Trace(1, 13, [(0.15, 2.5, 140), .. Enumerable.Range(0, 4).SelectMany(_ => new[] { (0.065, 3.4, 178), (0.03, 2.0, 160) }), (0.47, 2.2, 158)]);
        var tempo = Trace(2, 14, (0.2, 2.5, 140), (0.4, 3.2, 172), (0.4, 2.3, 158));
        var before = Read([Steady(4, 24), Steady(3, 26)]);

        var after = Read([Steady(4, 24), Steady(3, 26), tempo, fourByFour]);

        after.ShouldBe(before);
        after.Status.ShouldBe(EnduranceStatus.Durable);
        // The same when the plan says what they were.
        Read([Steady(4, 24), Steady(3, 26), tempo, fourByFour], [Planned(2, SessionType.Tempo, 14), Planned(1, SessionType.Intervals, 13)]).ShouldBe(before);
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
