using System.Text.Json.Serialization;
using StartLine.Domain.Coaching;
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
/// <see cref="Level"/> and the four after it belong to version 5 plans and are null for every other: the runner's own answer
/// on how much the plan asks, <see cref="Workouts"/> only when it differs, and where they last changed it. The two distances
/// there are the plan's own (its last full week and long run before the change), never what was recorded. They're left out of
/// the serialised answers when null, so an older plan's answers keep the same stamp.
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
    DateOnly? RecentResultDate = null,
    TimeSpan? ReplanGoal = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TrainingLevel? Level = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TrainingLevel? Workouts = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateOnly? LevelFrom = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? LevelFromKm = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? LevelFromLongKm = null)
{
    public bool HasRaceSnapshot => DistanceKm is > 0 && RaceDate is not null;

    /// <summary>The latest replan, if the runner has rebuilt the plan after a setback.</summary>
    public PlanReplan? Replan => ReplanFrom is { } from && Setback is { } setback ? new PlanReplan(from, setback, RecentWeeklyKm) : null;

    /// <summary>
    /// The same answers with a new goal. A rebuilt plan keeps the goal it was rebuilt with, so the slower goal a rebuild
    /// suggests is only ever worked out once.
    /// </summary>
    public SavedPlanInputs WithGoal(TimeSpan goal) => this with { GoalTime = goal, ReplanGoal = Replan is null ? null : ReplanGoal ?? GoalTime };

    /// <summary>
    /// The same answers at a level, which only version 5 plans have, so an older plan becomes one. There is one way to say
    /// each thing: workouts as hard as the level are left out, and where the change starts is all there or not at all.
    /// </summary>
    /// <param name="change">Where the plan changes level part-way through. Null: the whole plan is at this level.</param>
    public SavedPlanInputs WithLevel(TrainingLevel level, TrainingLevel? workouts, PlanSwitch? change = null) => this with
    {
        GeneratorVersion = Math.Max(GeneratorVersion, TrainingPlanGenerator.LevelsVersion),
        Level = level,
        Workouts = workouts == level ? null : workouts,
        LevelFrom = change?.From,
        LevelFromKm = change?.FromKm,
        LevelFromLongKm = change?.FromLongRunKm,
    };

    /// <summary>Where the runner last changed the level, if they have. A method, so it's never stored or stamped a second time.</summary>
    public PlanSwitch? LevelChange() => (LevelFrom, LevelFromKm, LevelFromLongKm) is ({ } from, { } km, { } longKm) ? new PlanSwitch(from, km, longKm) : null;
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

    /// <summary>The sessions already run, as they were asked for. Null until something changes the plan around them.</summary>
    public PastTraining? Past { get; private set; }

    public void RememberPast(PastTraining past)
    {
        ArgumentNullException.ThrowIfNull(past);
        // While a rebuild has a change of level brought forward, the day the runner made it says where it goes back to.
        Past = past.KeptOn is null && IsLevelBroughtForward ? past with { KeptOn = Past!.KeptOn } : past;
    }

    /// <summary>A change always starts on a Monday after the day it was made, unless a rebuild has moved it since.</summary>
    private bool IsLevelBroughtForward => Past?.KeptOn >= Inputs.LevelFrom;

    /// <summary>The Monday the runner's change of level was made for, wherever a rebuild has it start for now.</summary>
    public DateOnly? LevelMadeFor() => IsLevelBroughtForward ? MondayFrom(Past!.KeptOn!.Value.AddDays(1)) : Inputs.LevelFrom;

    /// <summary>
    /// A rebuild made while a change of level is still ahead has the last word, so the change comes forward to the Monday the
    /// rebuild starts from: it then builds on what the runner had before both. Undoing the rebuild puts the change back.
    /// </summary>
    private DateOnly? LevelFromWith(PlanReplan? rebuild) =>
        Past?.KeptOn is not null && rebuild is not null && MondayFrom(rebuild.From) is var restart && restart < LevelMadeFor() ? restart : LevelMadeFor();

    private static DateOnly MondayFrom(DateOnly day) => day.AddDays((8 - (int)day.DayOfWeek) % 7);

    /// <summary>
    /// The finish the runner dreams of, kept beside the goal the plan trains for (<see cref="SavedPlanInputs.GoalTime"/>).
    /// It never changes a pace or a session. Null when they haven't set one.
    /// </summary>
    public TimeSpan? RaceAim { get; private set; }

    public static readonly TimeSpan FastestRaceAim = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan SlowestRaceAim = TimeSpan.FromHours(30);

    public GoalChange TrainForRaceAim(TimeSpan expected, DateOnly today, IReadOnlySet<DateOnly> blocked, IReadOnlyList<PrivateOutlookObservation>? evidence = null)
    {
        if (Status != SavedPlanStatus.Active || Prescription is null || RaceAim is not { } aim || Inputs.GoalTime != expected)
            throw new DomainException("Refresh your active private marathon plan before updating training.");
        var seconds = (int)aim.TotalSeconds - 1;
        var race = Prescription.Sessions.Single(s => s.Type == SessionType.Race);
        if (seconds is >= 7200 and <= 25200 && seconds < expected.TotalSeconds && race.Date < today.AddDays(42))
        {
            var supported = PrivateCoachPilotRevisionRules.ReviewPace((evidence ?? []).Where(b => b.Date >= today.AddDays(-42) && b.Date <= today && !b.Hurt
                && b.DistanceKm is >= 10 and <= 42.195 && (b.Effort >= 8 || b.Detected || b.Trial)).Select(b => Daniels.Vdot(b.DistanceKm * 1000, b.ElapsedSeconds)), null);
            if (race.Date < today.AddDays(GoalTraining.ClosedDays) || !double.IsFinite(supported) || supported > GoalTraining.TempoPace(seconds))
                throw new DomainException("A faster goal needs a supporting hard result of at least 10 km with four to six weeks left. Faster goals close inside four weeks.");
        }
        return TrainFor(seconds, today, blocked);
    }

    /// <summary>How far the runner's target has moved this plan from the paces it was written with. Null until they change it.</summary>
    public GoalTraining? GoalTraining { get; private set; }

    /// <summary>The plan as a new target would have it. Nothing changes here.</summary>
    public GoalChange PreviewGoal(int goalSeconds, DateOnly today, IReadOnlySet<DateOnly> blocked) => GoalTraining.Change(
        Prescription ?? throw new DomainException("Only a private marathon plan can train for a new target."),
        GoalTraining ?? GoalTraining.Recover(Prescription, CurrentGoal, PrescriptionChanges, PilotWrittenPrescription), CurrentGoal, goalSeconds, today, blocked,
        GoalTraining is null && GoalTraining.ChangedTheOldWay(Prescription, CurrentGoal));

    private int CurrentGoal => (int)Inputs.GoalTime.TotalSeconds;

    /// <summary>A session rewritten from the plan's paces of today has caught up with the target, so nothing is left behind on it.</summary>
    private List<SessionPaceShift> CatchUp(PrivatePrescription revised)
    {
        if (GoalTraining is not { Behind.Count: > 0 } training) return [];
        var was = Prescription!.Sessions.ToDictionary(s => s.Id);
        var now = revised.Sessions.ToDictionary(s => s.Id);
        var rebuilt = training.Behind.Where(b => !PrescriptionRevision.SameWorkPaces(was[b.SessionId], now[b.SessionId])).ToList();
        if (rebuilt.Count > 0) GoalTraining = training with { Behind = [.. training.Behind.Except(rebuilt)] };
        return rebuilt;
    }

    private GoalChange TrainFor(int goalSeconds, DateOnly today, IReadOnlySet<DateOnly> blocked)
    {
        var change = PreviewGoal(goalSeconds, today, blocked);
        PrescriptionRevision.EnsureOnlyFutureChanged(Prescription!, change.Plan, today);
        // The limits on later pace reviews count from what the target asks, not from the target before it.
        PilotWrittenPrescription = change.Shift(WrittenForPilot());
        Prescription = change.Plan;
        GoalTraining = change.Training;
        Inputs = Inputs.WithGoal(TimeSpan.FromSeconds(goalSeconds));
        return change;
    }

    /// <summary>The runner accepts the faster target their weekly coach suggested.</summary>
    public void TrainForCoachGoal(int goalSeconds, PrescriptionChange change, DateOnly today, IReadOnlySet<DateOnly> blocked)
    {
        ArgumentNullException.ThrowIfNull(change);
        EnsureCoachMayChange(change.WeekStart);
        if (goalSeconds >= Inputs.GoalTime.TotalSeconds || goalSeconds != MarathonProgression.NextTarget(Inputs.GoalTime, RaceAim))
            throw new DomainException("Review the updated marathon goal before applying this change.");
        TrainFor(goalSeconds, today, blocked);
        PrescriptionChanges = [.. PrescriptionChanges, change];
    }

    private void EnsureCoachMayChange(DateOnly week)
    {
        if (Prescription is null || Status != SavedPlanStatus.Active)
            throw new DomainException("Only the current private plan can be revised by the coach.");
        if (PrescriptionChanges.Any(c => c.WeekStart == week))
            throw new DomainException("The coach has already changed this week.");
    }

    public void SetRaceAim(TimeSpan? aim)
    {
        if (Status != SavedPlanStatus.Active) throw new DomainException("Only the current plan can have a race goal.");
        if (aim < FastestRaceAim || aim > SlowestRaceAim) throw new DomainException("Choose a finish time between 10 minutes and 30 hours.");
        RaceAim = aim;
    }

    /// <summary>A replacement plan for the same race keeps the runner's race goal.</summary>
    public void KeepRaceAimOf(SavedPlan previous)
    {
        ArgumentNullException.ThrowIfNull(previous);
        if (previous.RunnerId == RunnerId && previous.IsForSameRace(Inputs)) RaceAim ??= previous.RaceAim;
    }

    /// <summary>The suggested goal the runner last said no to, on any device. Forgotten once their goal changes.</summary>
    public TimeSpan? DeclinedGoal { get; private set; }

    /// <summary>How far a new suggestion must move from the one they declined before it's worth asking again.</summary>
    public const double WorthAskingAgain = 0.02;

    public void DeclineGoal(TimeSpan suggested) => DeclinedGoal = suggested;

    /// <summary>
    /// Whether they've already said no to this. A suggestion further the same way needs clearly new evidence; one the other
    /// way is a different question.
    /// </summary>
    public bool HasDeclined(TimeSpan suggested) => DeclinedGoal is { } no
        && no < Inputs.GoalTime == suggested < Inputs.GoalTime
        && (suggested < Inputs.GoalTime ? suggested > no * (1 - WorthAskingAgain) : suggested < no * (1 + WorthAskingAgain));

    public IReadOnlyList<SessionRevision> Adjustments { get; private set; } = [];

    /// <summary>Planned runs done on another day (<see cref="RunOnAnotherDay"/>), laid over everything else.</summary>
    public IReadOnlyList<RunOnAnotherDay> RanElsewhere { get; private set; } = [];

    /// <summary>Remembers the day a planned run was really done.</summary>
    public void PutOnDayRun(RunOnAnotherDay run)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (Status != SavedPlanStatus.Active) throw new DomainException("Only your current plan can change.");
        RanElsewhere = [.. RanElsewhere, run];
    }

    /// <summary>Forgets it again: the run is back where the plan has it.</summary>
    public void TakeOffDayRun(RunOnAnotherDay run) => RanElsewhere = [.. RanElsewhere.Where(r => r != run)];

    /// <summary>A plan built from this one's answers, breaks and changes, with those runs on the day they were done.</summary>
    public TrainingPlan AsRun(TrainingPlan plan) => RunOnAnotherDay.Lay(plan, RanElsewhere);

    /// <summary>
    /// The private prescription with each moved run on the day it moved to or was done, for comparing with what was run. The
    /// prescription itself keeps the days its coach wrote.
    /// </summary>
    public PrivatePrescription? PrescriptionAsRun => Prescription is not { } written || !Adjustments.Any(r => r.MovedFrom is not null) && RanElsewhere.Count == 0 ? Prescription : written with
    {
        Sessions = [.. written.Sessions.Select(s => s with
        {
            // An eased run is another kind than the coach wrote, but it's still that day's run.
            Date = RanElsewhere.LastOrDefault(r => r.Written == s.Date && s.Type != SessionType.Strength)?.Ran
                ?? Adjustments.LastOrDefault(r => r.MovedFrom == s.Date && r.OriginalType == s.Type)?.Date ?? s.Date,
        })],
    };

    /// <summary>Time off the runner planned, oldest first (<see cref="TrainingBreak"/>). The plan underneath stays as written.</summary>
    public IReadOnlyList<TrainingBreak> Breaks { get; private set; } = [];

    /// <summary>
    /// Adds a break, or changes one that isn't over. A break already under way keeps its first day. Single-day changes from the
    /// first day it affects are dropped: they were made to sessions that are now different.
    /// </summary>
    public void PlanBreak(TrainingBreak rest, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(rest);
        if (Status != SavedPlanStatus.Active) throw new DomainException("Only the current plan can have a break.");
        var earlier = Breaks.SingleOrDefault(b => b.Id == rest.Id);
        // A new break may have begun already, or be over: life isn't always planned. One already saved keeps its first day.
        if (earlier is null ? rest.From < today && rest.EnteredOn != today : earlier.Back < today || rest.Back < today || (earlier.From < today ? rest.From != earlier.From : rest.From < today))
            throw new DomainException("Days already gone stay as they were. To change when a break began, cancel it and enter it again.");
        // Told about it afterwards, they're already training again.
        if (earlier is null && rest.Back < today) rest = rest with { WelcomedBack = today };
        if (earlier is null && Breaks.Count >= TrainingBreaks.MaxPerPlan) throw new DomainException($"A plan can have up to {TrainingBreaks.MaxPerPlan} breaks.");
        TrainingBreaks.EnsureValid(rest, Inputs.RaceDate ?? DateOnly.MaxValue, Breaks);
        Breaks = [.. Breaks.Where(b => b.Id != rest.Id).Append(rest).OrderBy(b => b.From)];
        var from = earlier is null ? rest.From : new[] { rest.From, earlier.From, today }.Where(d => d >= today).Min();
        if (from < today) from = today;
        Adjustments = [.. Adjustments.Where(r => r.Date < from && (r.MovedFrom is null || r.MovedFrom < from))];
    }

    /// <summary>Takes back a break that hasn't started, or one entered after it began, as if it was never planned.</summary>
    public void CancelBreak(Guid id, DateOnly today)
    {
        var rest = Breaks.SingleOrDefault(b => b.Id == id);
        if (Status != SavedPlanStatus.Active || rest is null || rest.From < today && rest.EnteredOn is null) throw new DomainException("Only a break that hasn't started can be cancelled. Resume early instead.");
        Breaks = [.. Breaks.Where(b => b.Id != id)];
        // The race goes back with it, unless the runner has changed the date again or planned another break across the old one.
        if (rest.RaceMoved is { } moved && Inputs.RaceDate == moved.To && Breaks.All(b => b.Back <= moved.From))
            Update(Inputs with { RaceDate = moved.From });
        var from = rest.From > today ? rest.From : today;
        Adjustments = [.. Adjustments.Where(r => r.Date < from && (r.MovedFrom is null || r.MovedFrom < from))];
    }

    /// <summary>The runner says they're ready to train again, so the app stops asking.</summary>
    public void WelcomeBack(Guid id, DateOnly today)
    {
        if (!Breaks.Any(b => b.Id == id && b.Back <= today)) throw new DomainException("This break isn't over yet.");
        Breaks = [.. Breaks.Select(b => b.Id == id ? b with { WelcomedBack = b.WelcomedBack ?? today } : b)];
    }

    /// <summary>The coach's changes to a private prescription, oldest first, each with the sessions it replaced.</summary>
    public IReadOnlyList<PrescriptionChange> PrescriptionChanges { get; private set; } = [];

    public PrivateCoachPilotConsent PilotConsent { get; private set; } = new();

    /// <summary>Only the owner's classification and effort; no imported date, distance or time is copied.</summary>
    public IReadOnlyList<PrivateRecordingFeedback> PilotRecordingFeedback { get; private set; } = [];

    public void SetPilotRecordingFeedback(PrivateRecordingFeedback feedback)
    {
        if (feedback.ActivityId == Guid.Empty || (feedback.HardEffort ? feedback.Effort is not (>= 8 and <= 10) : feedback.Effort is not null))
            throw new DomainException("Confirm a hard elapsed-time effort of 8–10, or mark the recording as training only.");
        if (PilotRecordingFeedback.Count >= 1000 && !PilotRecordingFeedback.Any(f => f.ActivityId == feedback.ActivityId))
            throw new DomainException("Remove an older recording confirmation before adding another.");
        PilotRecordingFeedback = [.. PilotRecordingFeedback.Where(f => f.ActivityId != feedback.ActivityId), feedback];
    }

    public void DeletePilotRecordingFeedback(Guid activityId) =>
        PilotRecordingFeedback = [.. PilotRecordingFeedback.Where(f => f.ActivityId != activityId)];

    public IReadOnlyList<PrivateBenchmarkResult> PilotBenchmarks { get; private set; } = [];

    public IReadOnlyList<PrivateCoachPilotRevision> PilotRevisions { get; private set; } = [];

    /// <summary>The original prescription, reconstructed before the first pilot change, for a cumulative easing limit.</summary>
    public PrivatePrescription? PilotWrittenPrescription { get; private set; }

    public void SetPilotConsent(bool assistantAccess, bool autoEase)
    {
        PilotConsent = new(assistantAccess, autoEase);
    }

    public void AddPilotBenchmark(PrivateBenchmarkResult result, DateOnly today)
    {
        if (PilotBenchmarks.Count >= 100 || result.Id == Guid.Empty || result.Date > today || result.Date < today.AddDays(-730)
            || !double.IsFinite(result.DistanceKm) || result.DistanceKm is < 1 or > 60 || result.ElapsedSeconds is < 60 or > 86400
            || result.ElapsedSeconds / result.DistanceKm is < 90 or > 1800 || result.Effort is < 7 or > 10 || !Enum.IsDefined(result.Kind))
            throw new DomainException("Record a hard result from the last two years: 1–60 km, explicit elapsed time, effort 7–10, at most 100 results.");
        PilotBenchmarks = [.. PilotBenchmarks, result];
    }

    public void DeletePilotBenchmark(Guid id) => PilotBenchmarks = [.. PilotBenchmarks.Where(b => b.Id != id)];

    public PrivatePrescription WrittenForPilot()
    {
        if (PilotWrittenPrescription is { } written) return written;
        var original = Prescription ?? throw new DomainException("The pilot requires a private prescription.");
        foreach (var change in PrescriptionChanges.Reverse())
        {
            var before = change.Before.ToDictionary(s => s.Id);
            original = original with { Sessions = [.. original.Sessions.Select(s => before.GetValueOrDefault(s.Id) ?? s)], Paces = change.PacesBefore };
        }
        return original;
    }

    /// <summary>An untracked preview with the same stable session identities and existing run/gym adjustments.</summary>
    public SavedPlan PreviewPilotPrescription(PrivatePrescription revised) => new()
    {
        Id = Id,
        RunnerId = RunnerId,
        Name = Name,
        Inputs = Inputs,
        Status = Status,
        Prescription = revised,
        Adjustments = Adjustments,
        RanElsewhere = RanElsewhere,
        GymMoves = GymMoves,
    };

    public void ReviseByPilot(PrivatePrescription revised, PrivateCoachPilotRevision revision, DateOnly today, IReadOnlySet<DateOnly> protectedDates)
    {
        if (Prescription is null || Status != SavedPlanStatus.Active || PilotRevisions.Count >= 200)
            throw new DomainException("The current private plan can keep at most 200 pilot changes.");
        if (PilotRevisions.Any(r => r.Id == revision.Id || r.ReceiptHash == revision.ReceiptHash))
            throw new DomainException("This pilot change has already been recorded.");
        if (revision.Kind == PilotChangeKind.Undo)
        {
            PrescriptionRevision.EnsureOnlyFutureChanged(Prescription, revised, today);
            foreach (var old in Prescription.Sessions.Where(s => s.Type is SessionType.Race or SessionType.Strength || protectedDates.Contains(s.Date)))
                if (!PrescriptionRevision.Same(old, revised.Sessions.Single(s => s.Id == old.Id)))
                    throw new DomainException("Undo keeps the race, gym, logged runs and existing adjustments unchanged.");
            if (!PrivateCoachPilotRevisionRules.SamePaces(Prescription.Paces.Where(p => p.Zone is not (Domain.Running.PaceZone.Tempo or Domain.Running.PaceZone.Interval)).ToList(),
                    revised.Paces.Where(p => p.Zone is not (Domain.Running.PaceZone.Tempo or Domain.Running.PaceZone.Interval)).ToList()))
                throw new DomainException("Undo cannot change the race or easy pace bands.");
        }
        else PrivateCoachPilotRevisionRules.EnsureSafe(Prescription, revised, today, protectedDates);
        PilotWrittenPrescription ??= WrittenForPilot();
        Prescription = revised;
        PilotRevisions = [.. PilotRevisions, revision];
    }

    /// <summary>
    /// The weekly coach changes the current private prescription in place: same plan, same chapter, every tick kept. Only
    /// sessions after <paramref name="today"/> may differ, and a week gets one change at most.
    /// </summary>
    public void ReviseByCoach(PrivatePrescription revised, PrescriptionChange change, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(revised);
        ArgumentNullException.ThrowIfNull(change);
        EnsureCoachMayChange(change.WeekStart);
        PrescriptionRevision.EnsureOnlyFutureChanged(Prescription!, revised, today);
        // A pace change moves every run from where it stands. Anything else writes the run afresh.
        if (change.Kind != Coaching.CoachChangeKind.Paces) CatchUp(revised);
        Prescription = revised;
        PrescriptionChanges = [.. PrescriptionChanges, change];
    }

    /// <summary>
    /// The runner accepts a weekly recommendation: every edit lands in one revision, or none does. Each edit was checked
    /// against this plan by <see cref="WeeklyProposalRules"/>; the revision keeps the sessions before and after for undo.
    /// </summary>
    public void ReviseByWeeklyPlan(PrivatePrescription revised, WeeklyProposal proposal, DateOnly reviewWeek, DateTimeOffset now, string summary, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(revised);
        ArgumentNullException.ThrowIfNull(proposal);
        if (Prescription is null || Status != SavedPlanStatus.Active)
            throw new DomainException("Only the current private plan can be revised by the coach.");
        if (PrescriptionChanges.Any(c => c.WeekStart == reviewWeek && c.UndoneAt is null))
            throw new DomainException("The coach has already changed this week.");
        var gym = WeeklyProposalRules.GymIds(proposal);
        if (GymCompletions.Any(c => gym.Contains(c.SessionId)) || GymMoves.Any(m => gym.Contains(m.SessionId)
            && Prescription.Sessions.Single(s => s.Id == m.SessionId).Date != revised.Sessions.Single(s => s.Id == m.SessionId).Date))
            throw new DomainException("You have moved or finished a gym session in this recommendation.");
        PrescriptionRevision.EnsureWeeklyPlanChange(Prescription, revised, gym, today);
        var ids = proposal.Edits.Select(e => e.SessionId).ToHashSet();
        PrescriptionChanges = [.. PrescriptionChanges, new PrescriptionChange(reviewWeek, now, Coaching.CoachChangeKind.WeeklyPlan, summary,
            [.. Prescription.Sessions.Where(s => ids.Contains(s.Id))], Prescription.Paces)
        {
            After = [.. revised.Sessions.Where(s => ids.Contains(s.Id))],
            Behind = CatchUp(revised) is { Count: > 0 } behind ? behind : null,
        }];
        Prescription = revised;
    }

    /// <summary>
    /// Puts back every session a weekly recommendation changed, together. Refused when any of them is today or past, has
    /// been logged, or was changed again since: undo never overwrites newer work.
    /// </summary>
    public void UndoWeeklyPlan(DateOnly reviewWeek, DateOnly today, IReadOnlySet<DateOnly> logged, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(logged);
        if (Prescription is null || Status != SavedPlanStatus.Active)
            throw new DomainException("Only the current private plan can be changed.");
        var index = PrescriptionChanges.ToList().FindIndex(c => c.WeekStart == reviewWeek && c.Kind == Coaching.CoachChangeKind.WeeklyPlan && c.UndoneAt is null);
        if (index < 0 || PrescriptionChanges[index].After is not { } after)
            throw new DomainException("There is no coach change for that week to undo.");
        var change = PrescriptionChanges[index];
        var ids = change.Before.Select(s => s.Id).ToHashSet();
        if (PrescriptionChanges.Skip(index + 1).Any(c => c.UndoneAt is null && c.Before.Any(s => ids.Contains(s.Id))))
            throw new DomainException("A newer change touched the same sessions. Undo that first.");
        if (!PrivateCoachPilotRevisionRules.SameRacePace(change.PacesBefore, Prescription.Paces))
            throw new DomainException("Your target has changed since. Undo isn't possible.");
        var current = Prescription.Sessions.ToDictionary(s => s.Id);
        var stays = new HashSet<Guid>();
        foreach (var written in after)
        {
            if (!current.TryGetValue(written.Id, out var now_) || !PrescriptionRevision.Same(now_, written))
                throw new DomainException("These sessions have changed since. Undo isn't possible.");
            if (now_.Type == SessionType.Strength)
            {
                // Gym that is done, has come or was moved since stays as it is, and the runs still go back.
                if (!GymCanGoBack(change.Before.Single(s => s.Id == now_.Id), now_, today)) stays.Add(now_.Id);
                continue;
            }

            if (now_.Date <= today || logged.Contains(now_.Date) || Adjustments.Any(a => a.Date == now_.Date))
                throw new DomainException("A changed session is today, past or already logged. Undo isn't possible.");
        }

        if (stays.Count == after.Count)
            throw new DomainException("This gym session is done, has come or was moved since. Undo isn't possible.");
        var before = change.Before.Where(s => !stays.Contains(s.Id)).ToDictionary(s => s.Id);
        var restored = Prescription with { Sessions = [.. Prescription.Sessions.Select(s => before.GetValueOrDefault(s.Id) ?? s)] };
        PrescriptionRevision.EnsureWeeklyPlanChange(Prescription, restored, before.Values.Where(s => s.Type == SessionType.Strength).Select(s => s.Id).ToHashSet(), today, undo: true);
        Prescription = restored;
        if (change.Behind is { } left && GoalTraining is { } training) GoalTraining = training with { Behind = [.. training.Behind, .. left] };
        PrescriptionChanges = [.. PrescriptionChanges.Select((c, i) => i == index ? c with { UndoneAt = now } : c)];
    }

    /// <summary>Whether a gym session the coach changed can still go back: ahead on both days, not done, not moved since and its old day free.</summary>
    private bool GymCanGoBack(PrivateSession before, PrivateSession now, DateOnly today)
    {
        var gym = GymFacts.Of(this);
        return !gym.IsDone(now.Id) && gym.DayOf(now) > today && before.Date > today
            && (before.Date == now.Date || !gym.IsMoved(now.Id) && !GymAdaptation.HasGym(Prescription!, gym, now.Id, before.Date));
    }

    /// <summary>Whether <see cref="UndoWeeklyPlan"/> has something it may still put back: every run it changed is ahead, or there are none and gym can go back.</summary>
    public bool CanUndoWeeklyPlan(PrescriptionChange change, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change is not { Kind: CoachChangeKind.WeeklyPlan, After: { } after, UndoneAt: null } || Prescription is null) return false;
        var runs = after.Where(s => s.Type != SessionType.Strength).ToList();
        return runs.Count > 0 ? runs.All(s => s.Date > today) : after.Any(s => GymCanGoBack(change.Before.Single(b => b.Id == s.Id), s, today));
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
        if (inputs.GoalTime != Inputs.GoalTime) DeclinedGoal = null;
        if (inputs.Replan != Inputs.Replan)
        {
            if (inputs.LevelFrom is not null) inputs = inputs with { LevelFrom = LevelFromWith(inputs.Replan) };
            // It reaches the days a change of level kept earlier this week as well, and undoing it brings them back.
            if (Past is { KeptFrom: not null }) Past = Past with { RebuiltFrom = inputs.ReplanFrom };
        }

        Inputs = inputs;
    }

    /// <summary>
    /// Makes the current plan easier or harder. Single-day changes from the first day it affects are dropped: they were made
    /// to sessions that are now different.
    /// </summary>
    /// <param name="change">Where it starts from in a plan already under way. Null: the whole plan.</param>
    public void ChangeLevel(TrainingLevel level, TrainingLevel? workouts, PlanSwitch? change, DateOnly from)
    {
        Update(Inputs.WithLevel(level, workouts, change));
        Adjustments = [.. Adjustments.Where(r => r.Date < from && (r.MovedFrom is null || r.MovedFrom < from))];
    }

    /// <summary>
    /// Rebuilds the current plan from a setback onwards. A plan keeps one replan: a second one replaces the first, and
    /// null undoes it, so the plan is back as first built.
    /// </summary>
    public void Replan(PlanReplan? replan) =>
        Update(Inputs with { ReplanFrom = replan?.From, Setback = replan?.Setback, RecentWeeklyKm = replan?.RecentWeeklyKm, ReplanGoal = replan is null ? null : Inputs.GoalTime });

    public void AdjustRemainingWeek(IReadOnlyList<SessionRevision> revisions, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(revisions);
        if (Status != SavedPlanStatus.Active || revisions.Any(r => r.AppliedOn != today || r.Date <= today
            || r.Date > today.AddDays(6 - ((int)today.DayOfWeek + 6) % 7) || r.OriginalType is SessionType.Strength or SessionType.Race
            || r.EasyKm is < RemainingWeek.MinimumRunKm || r.EasyKm is { } km && !double.IsFinite(km)
            || r.EasyKm > r.OriginalKm || r.EasyKm > RemainingWeek.ResetRunLimitKm))
            throw new DomainException("Only upcoming runs in the current week can be eased. Past sessions stay unchanged.");
        Adjustments = [.. MergeAdjustments(Adjustments, revisions)];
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
    /// its earlier move, and moving it back to the day it was written cancels the move and that day's rest. A change to a day
    /// belongs to the run that's there: when that run moved in, the change is kept on its move and goes wherever it goes next.
    /// The rest a run leaves behind stays that run's own, whatever arrives there later.
    /// </summary>
    public static IReadOnlyList<SessionRevision> MergeAdjustments(IEnumerable<SessionRevision> saved, IEnumerable<SessionRevision> revisions)
    {
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(revisions);
        var before = saved.ToList();
        var asked = revisions.ToList();
        var changes = before.ToDictionary(r => (r.Date, r.MovedFrom));
        foreach (var revision in asked)
        {
            if (revision.MovedFrom is { } from)
            {
                // The run as it is now: where it last moved to, or changed on the day it was written.
                var run = changes.Values.LastOrDefault(r => r.MovedFrom == from) ?? before.LastOrDefault(r => r.Date == from && r.MovedFrom is null && r.EasyKm is not null);
                // A missed session made up again starts as written, whatever became of it the last time.
                var keepsChange = run is not null && !run.OnlyMoves() && run.RunsAs() == revision.OriginalType;
                var moved = (keepsChange ? run! : revision) with { AppliedOn = revision.AppliedOn, Date = revision.Date, MovedFrom = from };
                if (run is not null) moved = moved with { OriginalType = run.OriginalType, OriginalTitle = run.OriginalTitle, OriginalKm = run.OriginalKm };
                foreach (var earlier in changes.Keys.Where(k => k.MovedFrom == from).ToList()) changes.Remove(earlier);
                if (from != revision.Date) changes[(revision.Date, from)] = moved;
                else if (moved.OnlyMoves()) changes.Remove((from, null));
                else changes[(from, null)] = moved with { MovedFrom = null };
                continue;
            }

            // A run leaving in the same change rests its own day. Anything else is for the run that's there now.
            var here = asked.Any(r => r.MovedFrom == revision.Date) ? null
                : changes.Values.LastOrDefault(r => r.MovedFrom is not null && r.Date == revision.Date && r.RunsAs() == revision.OriginalType);
            var key = (revision.Date, here?.MovedFrom);
            changes[key] = changes.TryGetValue(key, out var original)
                ? revision with { MovedFrom = original.MovedFrom, OriginalType = original.OriginalType, OriginalTitle = original.OriginalTitle, OriginalKm = original.OriginalKm }
                : revision;
        }

        return [.. changes.Values.OrderBy(r => r.Date)];
    }

    /// <summary>
    /// Puts upcoming days back as the plan first wrote them. Past days keep whatever was applied then, except a move that
    /// also touches a day ahead: it's undone whole, so its run is planned once, on the day it was written.
    /// </summary>
    public void RestoreOriginal(IReadOnlyCollection<DateOnly> dates, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(dates);
        if (Status != SavedPlanStatus.Active)
            throw new DomainException("Only your current plan can change.");
        // A move is undone whole: restoring either end restores both. One that's over isn't touched.
        var restore = DatesRestoredWith([.. DatesRestoredWith(dates).Where(d => d >= today)]).ToHashSet();
        var undone = Adjustments.Where(r => r.MovedFrom is not null && restore.Contains(r.Date)).ToList();
        // On a day gone by, only the move goes, and the rest it left there.
        bool PartOfMove(SessionRevision r) => undone.Contains(r) || r.EasyKm is null && undone.Any(m => m.MovedFrom == r.Date);
        Adjustments = [.. Adjustments.Where(r => !(restore.Contains(r.Date) && (r.Date >= today || PartOfMove(r))))];
    }

    /// <summary>
    /// These days and every day their moves tie them to. A run that goes back to a day another has moved to since sends that
    /// one home too, so a restore never loses a run.
    /// </summary>
    public IReadOnlyList<DateOnly> DatesRestoredWith(IReadOnlyCollection<DateOnly> dates)
    {
        ArgumentNullException.ThrowIfNull(dates);
        var tied = dates.ToHashSet();
        while (Adjustments.FirstOrDefault(r => r.MovedFrom is { } from && tied.Contains(r.Date) != tied.Contains(from)) is { MovedFrom: { } origin } move)
            tied.UnionWith([move.Date, origin]);
        return [.. tied];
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
