using System.Globalization;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;

namespace StartLine.Domain.Coaching;

/// <summary>A strength session the runner's watch recorded. It can't say whether it was upper or lower body.</summary>
public sealed record PersonalGymSession(DateOnly Date, double Minutes);

/// <summary>What the runner has already decided or done in the gym, and where their runs really are.</summary>
public sealed record GymFacts(IReadOnlyList<PrivateGymMove> Moves, IReadOnlyList<PrivateGymCompletion> Completions)
{
    public static GymFacts None { get; } = new([], []);

    /// <summary>Runs on another day than the plan wrote, because the runner moved them.</summary>
    public IReadOnlyDictionary<Guid, DateOnly> RunDays { get; init; } = new Dictionary<Guid, DateOnly>();

    public static GymFacts Of(SavedPlan saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        if (saved.Prescription is not { } written) return None;
        return new GymFacts(saved.GymMoves, saved.GymCompletions)
        {
            RunDays = written.Sessions.Zip(saved.PrescriptionAsRun!.Sessions).Where(p => p.First.Type != SessionType.Strength && p.First.Date != p.Second.Date)
                .ToDictionary(p => p.First.Id, p => p.Second.Date),
        };
    }

    /// <summary>The day a session is really on.</summary>
    public DateOnly DayOf(PrivateSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Type == SessionType.Strength ? Moves.SingleOrDefault(m => m.SessionId == session.Id)?.Date ?? session.Date
            : RunDays.TryGetValue(session.Id, out var day) ? day : session.Date;
    }

    public bool IsDone(Guid sessionId) => Completions.Any(c => c.SessionId == sessionId);

    public bool IsMoved(Guid sessionId) => Moves.Any(m => m.SessionId == sessionId);

    /// <summary>The plan with every gym session on the day the runner moved it to.</summary>
    public PrivatePrescription Overlay(PrivatePrescription plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return Moves.Count == 0 ? plan : plan with { Sessions = [.. plan.Sessions.Select(s => s.Type == SessionType.Strength && IsMoved(s.Id) ? s with { Date = DayOf(s) } : s)] };
    }
}

/// <summary>
/// The one thing the weekly coach may do to gym: move a hard lower-body session away from a demanding run, or make it
/// lighter. Never harder, never upper body, never a session the runner has done, and never to another day when they
/// chose the day themselves.
/// </summary>
public static class GymAdaptation
{
    /// <summary>A leg day this hard is still in the legs two days later.</summary>
    public const int HardEffort = 7;
    public const int DaysInTheLegs = 2;
    public const int LightEffort = 5;
    public const int FewestSets = 2;
    public const int FewestMinutes = 15;
    private const double LighterShare = 0.6;
    private const string LighterNote = "Lighter than written: easy weights, and stop well before failure.";

    public static bool IsDemanding(PrivateSession session) => PrivatePrescription.IsHard(session) || WeeklyAssessments.IsLong(session.Type);

    public static bool IsHardLegDay(PrivateSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session is { Gym: GymClass.Lower, ReducedLoad: false, TargetRpe: >= HardEffort };
    }

    /// <summary>The first demanding run from a day on that still has that day's leg work in it.</summary>
    public static PrivateSession? RunAfter(PrivatePrescription plan, GymFacts gym, DateOnly day)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(gym);
        return plan.Sessions.Where(s => IsDemanding(s) && gym.DayOf(s).DayNumber - day.DayNumber is >= 0 and <= DaysInTheLegs).MinBy(gym.DayOf);
    }

    /// <summary>A race on the way is still in the legs that day.</summary>
    private static bool AfterRace(IEnumerable<PrivateSession> sessions, GymFacts gym, DateOnly day) =>
        sessions.Any(s => s.Event == true && day.DayNumber - gym.DayOf(s).DayNumber is > 0 and <= DaysInTheLegs);

    /// <summary>The same session with fewer sets, less time and less effort, or null when it's already as light as it gets.</summary>
    public static PrivateSession? Lighter(PrivateSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session is not { Gym: GymClass.Lower, DurationMinutes: { } minutes }) return null;
        var shorter = Math.Min(minutes, Math.Max(FewestMinutes, (int)Math.Round(minutes * LighterShare / 5) * 5));
        int? sets = session.Sets is { } written ? Math.Min(written, Math.Max(FewestSets, (int)Math.Ceiling(written * LighterShare))) : null;
        var lighter = session with { DurationMinutes = shorter, Sets = sets, ReducedLoad = true, TargetRpe = Math.Min(session.TargetRpe, LightEffort) };
        if (PrescriptionRevision.Same(session, lighter)) return null;
        var notes = session.Notes is null || session.Notes.StartsWith(LighterNote, StringComparison.Ordinal) ? session.Notes ?? LighterNote : $"{LighterNote} {session.Notes}";
        return lighter with { Notes = notes.Length > 1000 ? notes[..1000] : notes };
    }

    /// <summary>What to do with next week's leg days: nothing, unless recovery or a demanding run asks for it.</summary>
    public static IReadOnlyList<SessionEdit> Suggest(WeeklyEvidence evidence, WeeklyAssessment assessment)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(assessment);
        var gym = evidence.Gym;
        // Legs get lighter in the weeks the runs do. A planned lighter week is already written with light legs.
        var recovering = assessment.Recovery.Status is RecoveryState.Stop or RecoveryState.Strained || WeeklyPlanner.Consolidates(evidence, assessment);
        var plan = evidence.Plan;
        var edits = new List<SessionEdit>();
        foreach (var legs in plan.Sessions.Where(s => s.Gym == GymClass.Lower && !gym.IsDone(s.Id) && Open(evidence, s.Date) && Open(evidence, gym.DayOf(s))).OrderBy(gym.DayOf).ToList())
        {
            var day = gym.DayOf(legs);
            SessionEdit? edit = null;
            if (recovering)
            {
                if (Lighter(legs) is { } easier) edit = new SessionEdit(legs.Id, legs, easier, "Lighter leg work while you recover.");
            }
            else if (IsHardLegDay(legs) && RunAfter(plan, gym, day) is { } run)
            {
                if (!gym.IsMoved(legs.Id) && FreeDay(evidence, plan, legs) is { } free)
                    edit = new SessionEdit(legs.Id, legs, legs with { Date = free },
                        string.Create(CultureInfo.InvariantCulture, $"Leg day moves from {day:ddd d MMM} to {free:ddd d MMM}, clear of {run.Title} on {gym.DayOf(run):ddd d MMM}."));
                else if (Lighter(legs) is { } easier)
                    edit = new SessionEdit(legs.Id, legs, easier,
                        string.Create(CultureInfo.InvariantCulture, $"Lighter leg day on {day:ddd d MMM}: {run.Title} is on {gym.DayOf(run):ddd d MMM}."));
            }

            if (edit is null) continue;
            edits.Add(gym.IsMoved(legs.Id) ? edit with { MovedTo = day } : edit);
            plan = Applied(plan, [edit]);
        }

        return edits;
    }

    /// <summary>
    /// The recommendation without the gym changes whose day has come. A Monday leg day must not take Wednesday's easing with
    /// it. A recommendation with nothing else in it stays whole, and the rules then refuse it.
    /// </summary>
    public static WeeklyProposal StillAhead(WeeklyProposal proposal, GymFacts gym, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        ArgumentNullException.ThrowIfNull(gym);
        var left = proposal.Edits.Where(e => e.Before.Type != SessionType.Strength
            || e.Before.Date > today && e.After.Date > today && gym.DayOf(e.Before) > today).ToList();
        return left.Count == 0 || left.Count == proposal.Edits.Count ? proposal : proposal with
        {
            Edits = left,
            Rationale = [.. proposal.Rationale.Where(r => !proposal.Edits.Any(e => e.Reason == r) || left.Any(e => e.Reason == r))],
        };
    }

    public static PrivatePrescription Applied(PrivatePrescription plan, IReadOnlyList<SessionEdit> edits)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(edits);
        return edits.Count == 0 ? plan : plan with { Sessions = [.. plan.Sessions.Select(s => edits.SingleOrDefault(e => e.SessionId == s.Id)?.After ?? s)] };
    }

    /// <summary>Throws unless this is an easing or a safe move of a lower-body session that is still ahead.</summary>
    public static void EnsureAllowed(PrivatePrescription plan, PrivatePrescription revised, SessionEdit edit, DateOnly forWeek, DateOnly today,
        IReadOnlySet<DateOnly> protectedDates, GymFacts gym)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(revised);
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(protectedDates);
        ArgumentNullException.ThrowIfNull(gym);
        var (before, after) = (edit.Before, edit.After);
        bool Ahead(DateOnly day) => day > today && day >= forWeek && day < forWeek.AddDays(7) && !protectedDates.Contains(day);
        if (before.Gym != GymClass.Lower || gym.IsDone(before.Id) || !Ahead(before.Date) || !Ahead(gym.DayOf(before)) || !Ahead(after.Date))
            throw new DomainException("The weekly coach only changes a lower-body session that is still ahead.");
        if (!OnlyEased(before, after)) throw new DomainException("The weekly coach can move a leg day or make it lighter, never harder.");
        if (after.Date == before.Date) return;
        if (gym.IsMoved(before.Id)) throw new DomainException("You chose this gym session's day, so the coach leaves it there.");
        if (HasGym(plan, gym, before.Id, after.Date) || HasGym(revised, gym, before.Id, after.Date)) throw new DomainException("That day already has gym.");
        if (IsHardLegDay(after) && RunAfter(revised, gym, after.Date) is not null) throw new DomainException("That day is too close to a demanding run.");
        if (IsHardLegDay(after) && AfterRace(revised.Sessions, gym, after.Date)) throw new DomainException("That day is too soon after a race.");
    }

    /// <summary>The same gym session apart from its day and how much of it there is, and no part of it is more.</summary>
    internal static bool OnlyEased(PrivateSession before, PrivateSession after) =>
        before.Type == SessionType.Strength
        && PrescriptionRevision.Same(before, after with
        {
            Date = before.Date,
            DurationMinutes = before.DurationMinutes,
            Sets = before.Sets,
            ReducedLoad = before.ReducedLoad,
            TargetRpe = before.TargetRpe,
            Notes = before.Notes,
        })
        && after.DurationMinutes <= before.DurationMinutes && after.TargetRpe <= before.TargetRpe && (after.ReducedLoad || !before.ReducedLoad)
        && (before.Sets is null ? after.Sets is null : after.Sets <= before.Sets);

    /// <summary>Another gym session is on that day, as written or as moved.</summary>
    internal static bool HasGym(PrivatePrescription plan, GymFacts gym, Guid except, DateOnly day) =>
        plan.Sessions.Any(s => s.Type == SessionType.Strength && s.Id != except && (s.Date == day || gym.DayOf(s) == day));

    private static bool Open(WeeklyEvidence evidence, DateOnly day) =>
        day > evidence.Today && day >= evidence.ForWeek && day < evidence.ForWeek.AddDays(7) && !evidence.ProtectedDates.Contains(day);

    /// <summary>The nearest day that week without gym, clear of demanding runs and not next to another leg day.</summary>
    private static DateOnly? FreeDay(WeeklyEvidence evidence, PrivatePrescription plan, PrivateSession legs)
    {
        var gym = evidence.Gym;
        return Enumerable.Range(0, 7).Select(evidence.ForWeek.AddDays)
            .Where(day => day != legs.Date && Open(evidence, day) && !HasGym(plan, gym, legs.Id, day) && RunAfter(plan, gym, day) is null && !AfterRace(plan.Sessions.Concat(evidence.Written), gym, day)
                && !plan.Sessions.Any(s => s.Gym == GymClass.Lower && s.Id != legs.Id && Math.Abs(gym.DayOf(s).DayNumber - day.DayNumber) < 2))
            .OrderBy(day => Math.Abs(day.DayNumber - legs.Date.DayNumber)).ThenBy(day => day).Select(day => (DateOnly?)day).FirstOrDefault();
    }

    /// <summary>
    /// Leg days of the last two weeks that the watch saw run well past what was written. Said, never acted on: the plan is
    /// already light, so the change that's needed is the runner's.
    /// </summary>
    public static IReadOnlyList<string> Overruns(WeeklyEvidence evidence, IReadOnlyList<PersonalGymSession> recorded)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(recorded);
        return [.. evidence.Written.Where(s => s is { Gym: GymClass.Lower, DurationMinutes: not null })
            .Select(s => (Day: evidence.Gym.DayOf(s), Planned: s.DurationMinutes!.Value))
            .Where(s => s.Day >= evidence.ForWeek.AddDays(-14) && s.Day < evidence.ForWeek).OrderByDescending(s => s.Day)
            .Select(s => (s.Day, s.Planned, Actual: recorded.Where(r => r.Date == s.Day).Sum(r => r.Minutes)))
            .Where(s => s.Actual >= s.Planned * 1.5 && s.Actual >= s.Planned + 15).Take(1)
            .Select(s => string.Create(CultureInfo.InvariantCulture, $"Gym on {s.Day:ddd d MMM} took {s.Actual:0} min and the plan asked for {s.Planned} min of leg work. Stopping at the planned sets saves your legs for running."))];
    }
}
