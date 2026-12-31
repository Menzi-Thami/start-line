using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Running;

namespace StartLine.Domain.Plans;

/// <summary>What a target left on a session it couldn't change, so the next target still moves it by the right amount.</summary>
public sealed record SessionPaceShift(Guid SessionId, int Race, int Speed);

/// <summary>
/// How far the runner's target has moved a private marathon plan from the paces it was written with, in seconds per kilometre
/// (positive is faster). Every change starts from the written paces, so going back to the first target restores them exactly.
/// </summary>
/// <param name="WrittenGoalSeconds">The target the plan was written for.</param>
/// <param name="Behind">Moved or logged sessions that kept their paces when the target changed.</param>
public sealed record GoalTraining(int WrittenGoalSeconds, int Race, int Speed, IReadOnlyList<SessionPaceShift> Behind)
{
    /// <summary>The target alone moves tempo and intervals no further than this. Going further takes a result.</summary>
    public const int MaxSpeedShiftSeconds = 8;

    /// <summary>Targets close this long before the race.</summary>
    public const int ClosedDays = 28;

    private const double MarathonKm = 42.195;
    private const int MarathonMetres = 42195;

    public static bool IsMarathon(double raceKm) => Math.Abs(raceKm - MarathonKm) <= 0.1;

    /// <summary>The tempo pace that goes with a marathon time.</summary>
    public static double TempoPace(double goalSeconds) => Daniels.SecondsPerKm(Daniels.Vdot(MarathonMetres, goalSeconds), 0.87);

    public static GoalChange Change(PrivatePrescription plan, GoalTraining? before, int goalSeconds, int newGoalSeconds,
        DateOnly today, IReadOnlySet<DateOnly> blocked)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(blocked);
        var race = plan.Sessions.Single(s => s.Type == SessionType.Race);
        if (!IsMarathon(race.DistanceKm)) throw new DomainException("Only a marathon plan can train for a new target.");
        if (newGoalSeconds is < 7200 or > 25200) throw new DomainException("Choose a marathon goal above two hours and up to seven hours.");
        if (race.Date < today.AddDays(ClosedDays)) throw new DomainException("Your training target stays fixed for the last four weeks before the race.");
        if (blocked.Contains(race.Date)) throw new DomainException("The race has been edited.");

        var from = before ?? new GoalTraining(goalSeconds, 0, 0, []);
        var racePace = RacePace(from.WrittenGoalSeconds) - RacePace(newGoalSeconds);
        var wanted = WantedSpeed(plan, from, newGoalSeconds);
        var speed = Math.Clamp(wanted, -MaxSpeedShiftSeconds, MaxSpeedShiftSeconds);

        var behind = new List<SessionPaceShift>();
        var moves = new Dictionary<Guid, (int Race, int Speed)>();
        foreach (var session in plan.Sessions.Where(s => s.Date > today && s.Type != SessionType.Strength && !s.IsTimeTrial))
        {
            var own = from.Behind.FirstOrDefault(b => b.SessionId == session.Id) ?? new(session.Id, from.Race, from.Speed);
            if (!blocked.Contains(session.Date)) moves[session.Id] = (racePace - own.Race, speed - own.Speed);
            else if (own.Race != racePace || own.Speed != speed) behind.Add(own);
        }

        return new(Shifted(plan), new(from.WrittenGoalSeconds, racePace, speed, behind), wanted, Shifted);

        PrivatePrescription Shifted(PrivatePrescription source) => source with
        {
            Paces = [.. source.Paces.Select(p => PrescriptionRevision.Quicker(p, racePace - from.Race, speed - from.Speed))],
            Sessions = [.. source.Sessions.Select(s => moves.TryGetValue(s.Id, out var by) ? PrescriptionRevision.Quicker(s, by.Race, by.Speed) : s)],
        };
    }

    private static int RacePace(int goalSeconds) => (int)Math.Floor(goalSeconds / MarathonKm);

    /// <summary>
    /// As far as the target moves, and never past the tempo pace it needs: a plan whose tempo is already quick enough for a
    /// faster target keeps it.
    /// </summary>
    private static int WantedSpeed(PrivatePrescription plan, GoalTraining from, int newGoalSeconds)
    {
        if (newGoalSeconds == from.WrittenGoalSeconds || plan.Paces.SingleOrDefault(p => p.Zone == PaceZone.Tempo) is not { } tempo) return 0;
        var needed = TempoPace(newGoalSeconds);
        var step = TempoPace(from.WrittenGoalSeconds) - needed;
        var gap = (tempo.FastestSecondsPerKm + tempo.SlowestSecondsPerKm) / 2 + from.Speed - needed;
        return (int)Math.Round(step > 0 ? Math.Clamp(gap, 0, step) : Math.Clamp(gap, step, 0));
    }
}

/// <param name="WantedSpeed">What the target asked of tempo and intervals before the limit.</param>
/// <param name="Shift">The same move for another copy of these sessions.</param>
public sealed record GoalChange(PrivatePrescription Plan, GoalTraining Training, int WantedSpeed, Func<PrivatePrescription, PrivatePrescription> Shift)
{
    public bool Limited => Math.Abs(WantedSpeed) > GoalTraining.MaxSpeedShiftSeconds;
}
