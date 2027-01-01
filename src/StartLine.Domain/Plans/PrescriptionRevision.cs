using System.Text.RegularExpressions;
using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Running;

namespace StartLine.Domain.Plans;

/// <summary>
/// Changes a private prescription in place, from tomorrow on only. Every session up to and including today, the race,
/// gym sessions and every session id stay exactly as they were, so ticks, check-ins, gym completions and moves still line up.
/// </summary>
public static partial class PrescriptionRevision
{
    private static readonly PaceZone[] QualityZones = [PaceZone.Tempo, PaceZone.Interval, PaceZone.Race];
    private const double FastestPaceSeconds = 90;

    /// <summary>The runs a lighter week shortens. Quality sessions (and their warm-ups) stay as they are.</summary>
    private static readonly SessionType[] EasyOrLong = [SessionType.Easy, SessionType.Recovery, SessionType.EasyWithStrides, SessionType.Shakeout,
        SessionType.MediumLongRun, SessionType.LongRun, SessionType.LongRunFastFinish, SessionType.LongRunRacePace];

    public static PrivatePrescription Apply(PrivatePrescription prescription, CoachChange change, DateOnly today, IReadOnlySet<DateOnly> protectedDates)
    {
        ArgumentNullException.ThrowIfNull(prescription);
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(protectedDates);
        bool Changeable(PrivateSession s) => s.Date > today && s.Type != SessionType.Strength && !protectedDates.Contains(s.Date);
        switch (change.Kind)
        {
            case CoachChangeKind.AddDistance:
            case CoachChangeKind.MarathonBlock:
                return BuildMarathon(prescription, change, today, protectedDates);
            case CoachChangeKind.None:
                return prescription;
            case CoachChangeKind.LighterWeek:
                if (change.WeekStart is not { } monday || change.Factor is not (>= PersonalCoach.LightestWeek and < 1))
                    throw new DomainException("A lighter week needs its Monday and a factor between 0.85 and 1.");
                return prescription with
                {
                    Sessions = [.. prescription.Sessions.Select(s => Changeable(s) && EasyOrLong.Contains(s.Type) && s.Date >= monday && s.Date < monday.AddDays(7)
                        ? s with { Steps = [.. s.Steps.Select(step => Shorter(step, change.Factor!.Value))] } : s)],
                };
            case CoachChangeKind.EasyInstead:
                var target = prescription.Sessions.SingleOrDefault(s => s.Id == change.SessionId);
                if (target is null || !Changeable(target) || target.Type == SessionType.Race)
                    throw new DomainException("Only a future, unchanged quality session can become an easy run.");
                var easy = prescription.Paces.Single(p => p.Zone == PaceZone.Easy);
                var km = Math.Round(Math.Max(4, target.DistanceKm * 0.75), 1);
                var replacement = target with
                {
                    Type = SessionType.Easy,
                    Title = "Easy run (eased by your coach)",
                    TargetRpe = 3,
                    Zone = PaceZone.Easy,
                    Steps = [new PrivateStep(StepKind.Run, km, null, PaceZone.Easy, easy.FastestSecondsPerKm, easy.SlowestSecondsPerKm, "easy, conversational", 1, [])],
                };
                return prescription with { Sessions = [.. prescription.Sessions.Select(s => s.Id == target.Id ? replacement : s)] };
            case CoachChangeKind.Paces:
                if (change.PaceShiftSeconds is not { } shift || Math.Abs(shift) > PersonalCoach.MaxPaceShiftAfterTimeTrial || shift == 0)
                    throw new DomainException($"Paces move by 1 to {PersonalCoach.MaxPaceShiftAfterTimeTrial} seconds per kilometre at a time.");
                // Marathon pace belongs to the runner's target, so only a new target moves it.
                if (GoalTraining.IsMarathon(prescription.Sessions.Single(s => s.Type == SessionType.Race).DistanceKm))
                    return prescription with
                    {
                        Paces = [.. prescription.Paces.Select(p => Quicker(p, 0, shift))],
                        Sessions = [.. prescription.Sessions.Select(s => Changeable(s) && s.Type != SessionType.Race && !s.IsTimeTrial ? Quicker(s, 0, shift) : s)],
                    };
                return prescription with
                {
                    Paces = [.. prescription.Paces.Select(p => QualityZones.Contains(p.Zone) ? Faster(p, shift) : p)],
                    Sessions = [.. prescription.Sessions.Select(s => Changeable(s) || (s.Type == SessionType.Race && s.Date > today)
                        ? s with { Steps = [.. s.Steps.Select(step => Faster(step, shift))] } : s)],
                };
            default:
                throw new DomainException("Unknown coach change.");
        }
    }

    /// <summary>Throws unless every session up to and including today, every gym session and the race are unchanged.</summary>
    public static void EnsureOnlyFutureChanged(PrivatePrescription before, PrivatePrescription after, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var was = before.Sessions.ToDictionary(s => s.Id);
        var now = after.Sessions.ToDictionary(s => s.Id);
        if (!was.Keys.ToHashSet().SetEquals(now.Keys))
            throw new DomainException("A revision keeps every session; it never adds or removes one.");
        foreach (var (id, old) in was)
        {
            var updated = now[id];
            var mayChange = old.Date > today && updated.Date == old.Date && old.Type is not (SessionType.Strength or SessionType.Race);
            if (!mayChange && !Same(old, updated) && !(old.Type == SessionType.Race && old.Date > today && SameExceptPace(old, updated)))
                throw new DomainException("Only sessions after today can change; past sessions, gym and the race stay as they were.");
        }
    }

    /// <summary>
    /// The same guard for an accepted weekly plan, which may also ease or move the gym sessions it names. Any other gym
    /// session, and everything up to today, is still refused.
    /// </summary>
    internal static void EnsureWeeklyPlanChange(PrivatePrescription before, PrivatePrescription after, IReadOnlySet<Guid> gym, DateOnly today, bool undo = false)
    {
        var was = before.Sessions.Where(s => gym.Contains(s.Id)).ToDictionary(s => s.Id);
        foreach (var updated in after.Sessions.Where(s => was.ContainsKey(s.Id)))
        {
            var old = was[updated.Id];
            if (old.Date <= today || updated.Date <= today || !(undo ? GymAdaptation.OnlyEased(updated, old) : GymAdaptation.OnlyEased(old, updated)))
                throw new DomainException("Only a gym session after today can be moved or made lighter.");
        }

        EnsureOnlyFutureChanged(before, after with { Sessions = [.. after.Sessions.Select(s => was.GetValueOrDefault(s.Id) ?? s)] }, today);
    }

    private static PrivatePrescription BuildMarathon(PrivatePrescription plan, CoachChange change, DateOnly today, IReadOnlySet<DateOnly> blocked)
    {
        var race = plan.Sessions.Single(s => s.Type == SessionType.Race);
        if (change.WeekStart is not { } start || today >= start.AddDays(7) || race.Date < start.AddDays(28)
            || Math.Abs(race.DistanceKm - 42.195) > 0.1)
            throw new DomainException("This marathon suggestion has expired.");
        if (change.Kind != CoachChangeKind.AddDistance && change.GoalSeconds is not (>= 7200 and <= 25200))
            throw new DomainException("The marathon target is missing.");
        var pace = Math.Floor(change.GoalSeconds.GetValueOrDefault() / race.DistanceKm);
        var run = plan.Sessions.SingleOrDefault(s => s.Id == change.SessionId);
        if (run is null || run.Date <= today || blocked.Contains(run.Date) || run.Date < start || run.Date >= start.AddDays(7)
            || run.Steps is not [{ Kind: StepKind.Run, DistanceKm: > 0, Zone: PaceZone.Easy or PaceZone.LongRun }])
            throw new DomainException("This run can no longer be edited.");
        var step = run.Steps[0];
        var updated = change.Kind switch
        {
            CoachChangeKind.AddDistance when run.Type == SessionType.Easy && run.DistanceKm is >= 5 and <= 12 =>
                run with { Title = "Easy run", Steps = [step with { DistanceKm = run.DistanceKm + 1 }] },
            CoachChangeKind.MarathonBlock when run.Type == SessionType.LongRun && run.DistanceKm is >= 18 and <= 30 =>
                run with
                {
                    Type = SessionType.LongRunRacePace,
                    Title = "Long run with 4 km at marathon pace",
                    TargetRpe = 6,
                    Steps = [step with { DistanceKm = run.DistanceKm - 6 },
                        new PrivateStep(StepKind.Run, 4, null, PaceZone.Race, pace, pace + 5, "marathon pace", 1, []),
                        step with { DistanceKm = 2 }]
                },
            _ => throw new DomainException("The suggested run has changed."),
        };
        return plan with { Sessions = [.. plan.Sessions.Select(s => s.Id == run.Id ? updated : s)] };
    }

    internal static PrivatePace Quicker(PrivatePace pace, int race, int speed) => By(pace.Zone, race, speed) is var by and not 0
        ? pace with { FastestSecondsPerKm = pace.FastestSecondsPerKm - by, SlowestSecondsPerKm = pace.SlowestSecondsPerKm - by } : pace;

    /// <summary>Moves race pace, and tempo with intervals, by so many seconds per kilometre. Words that quote those paces move too.</summary>
    internal static PrivateSession Quicker(PrivateSession session, int race, int speed)
    {
        if (!Leaves(session.Steps).Any(s => By(s, race, speed) != 0)) return session;
        PrivateStep Step(PrivateStep step) => step.Kind == StepKind.Repeat ? step with { Steps = [.. step.Steps.Select(Step)] }
            : By(step, race, speed) is var by and not 0 && step.FastestSecondsPerKm is { } fast && step.SlowestSecondsPerKm is { } slow
                ? step with
                {
                    FastestSecondsPerKm = fast - by,
                    SlowestSecondsPerKm = slow - by,
                    Effort = WeeklyOperations.IsSteadyFinish(step) ? WeeklyOperations.SteadyFinish(fast - by) : Words(step.Effort),
                } : step;
        string? Words(string? text) => PrivateCoachPilotRevisionRules.RequotePaces(text, session.Steps, zone => By(zone, race, speed));
        return session with
        {
            Steps = [.. session.Steps.Select(Step)],
            Title = session.Type == SessionType.Race ? session.Title : Words(session.Title)!,
            Notes = Words(session.Notes),
        };
    }

    /// <summary>A steady finish is written from race pace, though it's no quicker than tempo, so it follows race pace.</summary>
    private static int By(PrivateStep step, int race, int speed) => WeeklyOperations.IsSteadyFinish(step) ? race : By(step.Zone, race, speed);

    private static IEnumerable<PrivateStep> Leaves(IEnumerable<PrivateStep> steps) => steps.SelectMany(s => s.Kind == StepKind.Repeat ? Leaves(s.Steps) : [s]);

    /// <summary>Has something a new target could move.</summary>
    internal static bool HasWorkPaces(PrivateSession session) => Leaves(session.Steps).Any(s => s.Zone is { } zone && QualityZones.Contains(zone) && s.FastestSecondsPerKm is not null);

    internal static IReadOnlyList<double> RacePaces(PrivateSession session) =>
        [.. Leaves(session.Steps).Where(s => s is { Zone: PaceZone.Race, FastestSecondsPerKm: not null }).Select(s => s.FastestSecondsPerKm!.Value)];

    /// <summary>The same work at the same paces, whatever happened to the distances around it.</summary>
    internal static bool SameWorkPaces(PrivateSession a, PrivateSession b)
    {
        static IEnumerable<(PaceZone?, double?, double?)> Work(PrivateSession s) => Leaves(s.Steps).Where(l => l.Zone is { } zone && QualityZones.Contains(zone))
            .Select(l => (l.Zone, l.FastestSecondsPerKm, l.SlowestSecondsPerKm)).Distinct();
        return Work(a).ToHashSet().SetEquals(Work(b));
    }

    private static int By(PaceZone? zone, int race, int speed) => zone switch
    {
        PaceZone.Race => race,
        PaceZone.Tempo or PaceZone.Interval => speed,
        _ => 0,
    };

    private static PrivateStep Shorter(PrivateStep step, double factor) =>
        step.Kind == StepKind.Repeat || step.DistanceKm is not { } km || step.Zone is not (PaceZone.Easy or PaceZone.LongRun or PaceZone.Recovery)
            ? step
            : step with { DistanceKm = Math.Max(0.5, Math.Round(km * factor, 2)) };

    private static PrivatePace Faster(PrivatePace pace, int shift) =>
        pace with { FastestSecondsPerKm = Math.Max(FastestPaceSeconds, pace.FastestSecondsPerKm - shift), SlowestSecondsPerKm = Math.Max(FastestPaceSeconds, pace.SlowestSecondsPerKm - shift) };

    private static PrivateStep Faster(PrivateStep step, int shift)
    {
        if (step.Kind == StepKind.Repeat) return step with { Steps = [.. step.Steps.Select(s => Faster(s, shift))] };
        if (step.Zone is not { } zone || !QualityZones.Contains(zone) || step.FastestSecondsPerKm is not { } fast || step.SlowestSecondsPerKm is not { } slow) return step;
        var newFast = Math.Max(FastestPaceSeconds, fast - shift);
        var newSlow = Math.Max(FastestPaceSeconds, slow - shift);
        // Words that quote the old band ("goal half pace 5:08-5:13") quote the new one.
        var effort = step.Effort is null ? null : PaceBand().Replace(step.Effort, $"{PersonalCoach.Clock(newFast)}-{PersonalCoach.Clock(newSlow)}");
        return step with { FastestSecondsPerKm = newFast, SlowestSecondsPerKm = newSlow, Effort = effort };
    }

    private static bool SameExceptPace(PrivateSession a, PrivateSession b) =>
        a.Date == b.Date && a.Type == b.Type && a.Title == b.Title && a.Steps.Count == b.Steps.Count
        && a.Steps.Zip(b.Steps).All(p => p.First.Kind == p.Second.Kind && p.First.DistanceKm.Equals(p.Second.DistanceKm));

    /// <summary>Two sessions are the same, step by step (records compare lists by reference, so this compares them by value).</summary>
    public static bool Same(PrivateSession a, PrivateSession b) =>
        a.Id == b.Id && a.Date == b.Date && a.Type == b.Type && a.Title == b.Title && a.TargetRpe == b.TargetRpe && a.Zone == b.Zone
        && a.Notes == b.Notes && a.Gym == b.Gym && a.DurationMinutes == b.DurationMinutes && a.ReducedLoad == b.ReducedLoad
        && a.TimeTrial == b.TimeTrial && a.Sets == b.Sets
        && a.Steps.Count == b.Steps.Count && a.Steps.Zip(b.Steps).All(p => Same(p.First, p.Second));

    private static bool Same(PrivateStep a, PrivateStep b) =>
        a.Kind == b.Kind && a.DistanceKm.Equals(b.DistanceKm) && a.DurationSeconds.Equals(b.DurationSeconds) && a.Zone == b.Zone
        && a.FastestSecondsPerKm.Equals(b.FastestSecondsPerKm) && a.SlowestSecondsPerKm.Equals(b.SlowestSecondsPerKm)
        && a.Effort == b.Effort && a.Times == b.Times && a.Steps.Count == b.Steps.Count && a.Steps.Zip(b.Steps).All(p => Same(p.First, p.Second));

    [GeneratedRegex(@"\d{1,2}:\d{2}\s*[-–]\s*\d{1,2}:\d{2}", RegexOptions.CultureInvariant, 200)]
    private static partial Regex PaceBand();
}

/// <summary>One coach change to a private plan, kept with the sessions it replaced so it can be explained and undone.</summary>
public sealed record PrescriptionChange(DateOnly WeekStart, DateTimeOffset At, CoachChangeKind Kind, string Summary,
    IReadOnlyList<PrivateSession> Before, IReadOnlyList<PrivatePace> PacesBefore)
{
    /// <summary>The sessions as the change wrote them. Only changes that keep these can be undone.</summary>
    public IReadOnlyList<PrivateSession>? After { get; init; }

    public DateTimeOffset? UndoneAt { get; init; }

    /// <summary>What an earlier target had left on the sessions it rebuilt, for undo.</summary>
    public IReadOnlyList<SessionPaceShift>? Behind { get; init; }
}
