using StartLine.Domain.Common;

namespace StartLine.Domain.Plans;

public enum SavedPlanStatus
{
    /// <summary>The runner's current plan. At most one per runner (a unique index in the database enforces it).</summary>
    Active,

    /// <summary>A past plan: replaced by a newer one. Kept read-only, with the runs that were matched to it.</summary>
    Archived,

    /// <summary>Race day has ended. The training prescription is history, independently of race results or recovery.</summary>
    Concluded,
}

/// <summary>
/// What the runner asked for, exactly as they asked for it. Catalogue races also keep their name, date and distance:
/// current plans follow the live calendar, while past plans and unavailable catalogue entries use that snapshot. Sessions are generated
/// from these inputs on read; nothing about the schedule is frozen here yet. A replan is stored the same way: as the
/// answers that rebuild the plan from a date, never as the rebuilt sessions. <see cref="GeneratorVersion"/> is the
/// generator version the plan was first built with, so a saved plan keeps its shape when newer versions arrive.
/// <see cref="StartOn"/> is the day the runner chose to start, if they chose one. <see cref="RunWalk"/> is their run/walk
/// choice; null is Auto, as every plan saved before it.
/// </summary>
public sealed record SavedPlanInputs(
    string? RaceSlug,
    string? RaceName,
    double? DistanceKm,
    DateOnly? RaceDate,
    TimeSpan GoalTime,
    IReadOnlyList<DayOfWeek> RunDays,
    DayOfWeek LongRunDay,
    double? CurrentWeeklyKm,
    Experience Experience,
    IReadOnlyList<DayOfWeek> StrengthDays,
    DateOnly PlanFrom,
    DateOnly? ReplanFrom = null,
    Setback? Setback = null,
    double? RecentWeeklyKm = null,
    int GeneratorVersion = TrainingPlanGenerator.OriginalVersion,
    DateOnly? StartOn = null,
    RunWalkMode? RunWalk = null,
    double? RecentResultKm = null,
    TimeSpan? RecentResultTime = null,
    DateOnly? RecentResultDate = null)
{
    public bool HasRaceSnapshot => DistanceKm is > 0 && RaceDate is not null;

    /// <summary>The latest replan, if the runner has rebuilt the plan after a setback.</summary>
    public PlanReplan? Replan => ReplanFrom is { } from && Setback is { } setback ? new PlanReplan(from, setback, RecentWeeklyKm) : null;
}

public sealed class SavedPlan
{
    public const int MaxNameLength = 100;
    /// <summary>One plan at a time: Overview, run matching and the dashboard all have a single answer.</summary>
    public const int MaxActivePerRunner = 1;

    private SavedPlan()
    {
    }

    public Guid Id { get; private set; }

    public Guid RunnerId { get; private set; }

    public string Name { get; private set; } = "";

    public SavedPlanInputs Inputs { get; private set; } = null!;

    public SavedPlanStatus Status { get; private set; }

    public PrivatePrescription? Prescription { get; private set; }

    public IReadOnlyList<PrivateGymCompletion> GymCompletions { get; private set; } = [];

    public IReadOnlyList<PrivateGymMove> GymMoves { get; private set; } = [];

    public static SavedPlan CreatePrivate(Guid runnerId, string name, SavedPlanInputs inputs, PrivatePrescription prescription)
    {
        var plan = Create(runnerId, name, inputs);
        plan.Prescription = prescription;
        return plan;
    }

    public void CompleteGym(Guid sessionId, int? effort, bool done, DateOnly today, DateTimeOffset now)
    {
        var session = Prescription?.Sessions.SingleOrDefault(s => s.Id == sessionId && s.Type == SessionType.Strength);
        var date = GymMoves.SingleOrDefault(m => m.SessionId == sessionId)?.Date ?? session?.Date;
        if (session is null || date > today || Status == SavedPlanStatus.Archived || effort is < 1 or > 10)
            throw new DomainException("Choose a gym session whose day has come, with optional effort from 1 to 10.");
        if (done && GymCompletions.SingleOrDefault(c => c.SessionId == sessionId) is { } existing && existing.Effort == effort) return;
        GymCompletions = [.. GymCompletions.Where(c => c.SessionId != sessionId), .. done ? new[] { new PrivateGymCompletion(sessionId, date!.Value, effort, now) } : []];
    }

    public void MoveGym(Guid sessionId, DateOnly? target, DateOnly today)
    {
        var session = Prescription?.Sessions.SingleOrDefault(s => s.Id == sessionId && s.Type == SessionType.Strength);
        var from = GymMoves.SingleOrDefault(m => m.SessionId == sessionId)?.Date ?? session?.Date;
        var date = target ?? session?.Date;
        if (session is null || Status != SavedPlanStatus.Active || from < today || date < today || date >= Inputs.RaceDate
            || date < Inputs.StartOn || date >= today.AddDays(14) || GymCompletions.Any(c => c.SessionId == sessionId)
            || Prescription!.Sessions.Where(s => s.Id != sessionId && s.Type == SessionType.Strength)
                .Any(s => (GymMoves.SingleOrDefault(m => m.SessionId == s.Id)?.Date ?? s.Date) == date))
            throw new DomainException("Move only a gym session that has not been logged, within the next two weeks, before the race, to a day without gym.");
        GymMoves = [.. GymMoves.Where(m => m.SessionId != sessionId), .. date == session.Date ? Array.Empty<PrivateGymMove>() : [new PrivateGymMove(sessionId, date!.Value)]];
    }

    public IReadOnlyList<SessionRevision> Adjustments { get; private set; } = [];

    /// <summary>The coach's changes to a private prescription, oldest first, each with the sessions it replaced.</summary>
    public IReadOnlyList<PrescriptionChange> PrescriptionChanges { get; private set; } = [];

    /// <summary>
    /// The weekly coach changes the current private prescription in place: same plan, same chapter, every tick kept. Only
    /// sessions after <paramref name="today"/> may differ, and a week gets one change at most.
    /// </summary>
    public void ReviseByCoach(PrivatePrescription revised, PrescriptionChange change, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(revised);
        ArgumentNullException.ThrowIfNull(change);
        if (Prescription is null || Status != SavedPlanStatus.Active)
            throw new DomainException("Only the current private plan can be revised by the coach.");
        if (PrescriptionChanges.Any(c => c.WeekStart == change.WeekStart))
            throw new DomainException("The coach has already changed this week.");
        PrescriptionRevision.EnsureOnlyFutureChanged(Prescription, revised, today);
        Prescription = revised;
        PrescriptionChanges = [.. PrescriptionChanges, change];
    }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Concurrency token: two devices editing one plan can't silently overwrite each other.</summary>
    public byte[] Version { get; private set; } = [];

    public static SavedPlan Create(Guid runnerId, string name, SavedPlanInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (runnerId == Guid.Empty)
        {
            throw new DomainException("A saved plan belongs to a runner.");
        }

        var plan = new SavedPlan
        {
            Id = Guid.NewGuid(),
            RunnerId = runnerId,
            Inputs = inputs,
            Status = SavedPlanStatus.Active,
        };
        plan.Rename(name);
        return plan;
    }

    /// <summary>Same race, new answers (a goal time, the days): the plan changes in place, keeping its id.</summary>
    public void Update(SavedPlanInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (Status != SavedPlanStatus.Active)
        {
            throw new DomainException("Only the current plan can be changed. Make a past plan current first.");
        }

        if (Prescription is not null)
            throw new DomainException("A private prescription cannot be regenerated. Import and review a replacement to change its running schedule.");
        Inputs = inputs;
    }

    /// <summary>
    /// Rebuilds the current plan from a setback onwards. A plan keeps one replan: a second one replaces the first, and
    /// null undoes it, so the plan is back as first built.
    /// </summary>
    public void Replan(PlanReplan? replan) =>
        Update(Inputs with { ReplanFrom = replan?.From, Setback = replan?.Setback, RecentWeeklyKm = replan?.RecentWeeklyKm });

    public void AdjustRemainingWeek(IReadOnlyList<SessionRevision> revisions, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(revisions);
        if (Status != SavedPlanStatus.Active || revisions.Any(r => r.AppliedOn != today || r.Date <= today
            || r.Date > today.AddDays(6 - ((int)today.DayOfWeek + 6) % 7) || r.OriginalType is SessionType.Strength or SessionType.Race
            || r.EasyKm is < RemainingWeek.MinimumRunKm || r.EasyKm is { } km && !double.IsFinite(km)
            || r.EasyKm > r.OriginalKm || r.EasyKm > RemainingWeek.ResetRunLimitKm))
            throw new DomainException("Only upcoming runs in the current week can be eased. Past sessions stay unchanged.");
        var changes = Adjustments.ToDictionary(r => (r.Date, r.MovedFrom));
        foreach (var revision in revisions)
            changes[(revision.Date, revision.MovedFrom)] = changes.TryGetValue((revision.Date, revision.MovedFrom), out var original)
                ? revision with { OriginalType = original.OriginalType, OriginalTitle = original.OriginalTitle, OriginalKm = original.OriginalKm }
                : revision;
        Adjustments = [.. changes.Values.OrderBy(r => r.Date)];
    }

    /// <summary>
    /// Applies a Life Happens change (<see cref="LifeHappens"/>): upcoming days in the next two weeks only, never the race or
    /// strength. A day changed before keeps its original prescription, so restoring it puts back the plan as first written.
    /// </summary>
    public void ApplyLifeChange(IReadOnlyList<SessionRevision> revisions, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(revisions);
        if (Status != SavedPlanStatus.Active || revisions.Count == 0 || revisions.Any(r => r.AppliedOn != today || r.Date < today
            || r.Date >= today.AddDays(LifeHappens.HorizonDays) || r.OriginalType is SessionType.Strength or SessionType.Race
            || r.EasyKm is { } km && (!double.IsFinite(km) || km < RemainingWeek.MinimumRunKm || km > r.OriginalKm)))
            throw new DomainException("Only upcoming runs in the next two weeks can change. Past sessions stay unchanged.");
        Adjustments = [.. MergeAdjustments(Adjustments, revisions)];
    }

    /// <summary>
    /// Applies one exact change to an upcoming run (<see cref="SessionAdjuster"/>): today to the next two weeks, never the race or
    /// strength, a rest or a steady run no more than <see cref="SessionAdjuster.MaxRunIncreaseShare"/> longer than it is, or an easy
    /// run no longer than the original. The adjuster decides what's allowed; this is the last check before anything is saved.
    /// </summary>
    public void ApplySessionAdjustment(SessionRevision revision, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(revision);
        var ceiling = revision.Type is { } kept && SessionAdjuster.IsSteady(kept) && kept == revision.OriginalType
            ? revision.OriginalKm * (1 + SessionAdjuster.MaxRunIncreaseShare) + 0.001
            : revision.OriginalKm;
        if (Status != SavedPlanStatus.Active || revision.AppliedOn != today || revision.Date < today || revision.MovedFrom is not null
            || revision.Date >= today.AddDays(LifeHappens.HorizonDays) || revision.OriginalType is SessionType.Strength or SessionType.Race
            || revision.EasyKm is { } km && (!double.IsFinite(km) || km < RemainingWeek.MinimumRunKm || km > ceiling)
            || revision.EasyFastestSecondsPerKm is { } fast && (!double.IsFinite(fast) || fast <= 0)
            || revision.EasySlowestSecondsPerKm is { } slow && (!double.IsFinite(slow) || slow <= 0))
            throw new DomainException("Only upcoming runs in the next two weeks can change. Past sessions stay unchanged.");
        Adjustments = [.. MergeAdjustments(Adjustments, [revision])];
    }

    /// <summary>
    /// Saved changes plus new ones, as the plan keeps them; used for the preview too, so it shows exactly what applying saves.
    /// A day changed before keeps its original prescription. A session is only ever in one place: moving it again replaces
    /// its earlier move, and moving it back to the day it was written cancels the move and that day's rest.
    /// </summary>
    public static IReadOnlyList<SessionRevision> MergeAdjustments(IEnumerable<SessionRevision> saved, IEnumerable<SessionRevision> revisions)
    {
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(revisions);
        var changes = saved.ToDictionary(r => (r.Date, r.MovedFrom));
        foreach (var revision in revisions)
        {
            if (revision.MovedFrom is { } from)
            {
                foreach (var earlier in changes.Keys.Where(k => k.MovedFrom == from).ToList()) changes.Remove(earlier);
                if (from == revision.Date)
                {
                    changes.Remove((from, null));
                    continue;
                }
            }

            changes[(revision.Date, revision.MovedFrom)] = changes.TryGetValue((revision.Date, revision.MovedFrom), out var original)
                ? revision with { OriginalType = original.OriginalType, OriginalTitle = original.OriginalTitle, OriginalKm = original.OriginalKm }
                : revision;
        }

        return [.. changes.Values.OrderBy(r => r.Date)];
    }

    /// <summary>Puts upcoming days back as the plan first wrote them. Past days keep whatever was applied then.</summary>
    public void RestoreOriginal(IReadOnlyCollection<DateOnly> dates, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(dates);
        if (Status != SavedPlanStatus.Active)
            throw new DomainException("Only your current plan can change.");
        // A move is undone whole: restoring either end restores both.
        var moves = Adjustments.Where(r => r.MovedFrom is { } from && (dates.Contains(r.Date) || dates.Contains(from))).ToList();
        var restore = dates.Concat(moves.Select(m => m.Date)).Concat(moves.Select(m => m.MovedFrom!.Value)).Where(d => d >= today).ToHashSet();
        Adjustments = [.. Adjustments.Where(r => !restore.Contains(r.Date))];
    }

    /// <summary>Is this the same race as <paramref name="inputs"/>: the same catalogue race, or the same named race on the same date.</summary>
    public bool IsForSameRace(SavedPlanInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        return Inputs.RaceSlug is { } slug
            ? string.Equals(slug, inputs.RaceSlug, StringComparison.OrdinalIgnoreCase)
            : inputs.RaceSlug is null
                && string.Equals(Inputs.RaceName?.Trim() ?? "Your race", inputs.RaceName?.Trim() ?? "Your race", StringComparison.OrdinalIgnoreCase)
                && Inputs.RaceDate == inputs.RaceDate;
    }

    /// <summary>Replaced by a newer plan: it becomes a past plan.</summary>
    public void Archive() => Status = SavedPlanStatus.Archived;

    /// <summary>End training after its local race day. This confirms no sessions and awards no race finish.</summary>
    public bool Conclude(DateOnly today)
    {
        if (Status != SavedPlanStatus.Active || Inputs.RaceDate is not { } raceDate || today <= raceDate) return false;
        Status = SavedPlanStatus.Concluded;
        return true;
    }

    /// <summary>A past plan made current again. The caller archives whichever plan was current.</summary>
    public void Restore()
    {
        if (Status == SavedPlanStatus.Concluded) throw new DomainException("This training plan has concluded. Choose a new race to train again.");
        Status = SavedPlanStatus.Active;
    }

    public void Rename(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > MaxNameLength)
        {
            throw new DomainException($"A plan name is required and can be at most {MaxNameLength} characters.");
        }

        Name = name.Trim();
    }
}
