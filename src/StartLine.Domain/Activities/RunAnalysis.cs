using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Activities;

public enum SectionReading { NoReference, OnPace, Quicker, Slower }

/// <summary>One stretch of a run, long enough to mean something. The last one is whatever was left.</summary>
/// <param name="HeartRate">Null unless every kilometre of the stretch recorded one.</param>
/// <param name="ClimbMetres">Net height gained or lost, null unless every kilometre recorded it.</param>
/// <param name="OffBySecondsPerKm">How far outside the target (or, without one, off the opening stretch). 0 on pace.</param>
public sealed record RunSection(double FromKm, double ToKm, double PaceSecondsPerKm, int? HeartRate, double? ClimbMetres,
    SectionReading Reading, double OffBySecondsPerKm);

/// <summary>Where a run changed most: everything before <see cref="FromKm"/> against everything after it.</summary>
/// <param name="SlowerBySecondsPerKm">Negative when the runner sped up.</param>
public sealed record PaceShift(double FromKm, double ToKm, double BeforePaceSecondsPerKm, double AfterPaceSecondsPerKm, double SlowerBySecondsPerKm,
    int? HeartRateBefore, int? HeartRateAfter, double? ClimbPerKmBefore, double? ClimbPerKmAfter);

public enum RunFactKind { EvenPace, PaceVaried, FinishedFaster, SlowedDown, OnTargetPace, QuickerThanTarget, StartedFast, HeartRateHeld, HeartRateClimbed, RepsHeld, RepsFaded, StoppedOnTheWay }
public enum FactTone { Good, Neutral, Watch }

/// <summary>Something the recording shows. <paramref name="Value"/> is seconds per km, percent or seconds stopped, by kind.</summary>
public sealed record RunFact(RunFactKind Kind, FactTone Tone, double? Value = null);

public enum CauseKind { Pacing, Climbing, TiredLegs, Endurance, LongRunsFading, MissedTraining, TiredBeforehand, Unwell, Pain, Target }

/// <summary>A possible explanation with the evidence behind it. Never listed without that evidence, and never called the reason.</summary>
public sealed record PossibleCause(CauseKind Kind, double? Value = null, double? Other = null);

public enum UnknownKind { WeatherFuelAndSleep, HeartRate, Elevation, RecentTraining, HowItFelt, RaceTarget, PaceChange }

public enum GoalEvidenceKind { NotEnoughEvidence, Supported, Stretch, TooQuick }

/// <summary>Whether earlier runs supported the race target. Says so only when a run shows it.</summary>
public sealed record GoalEvidence(GoalEvidenceKind Kind, double? PredictedSeconds = null, DateOnly? EffortDate = null, double? EffortMetres = null, double? EffortSeconds = null);

/// <summary>The last run of the same kind and about the same length.</summary>
public sealed record RunComparison(DateOnly Date, double DistanceKm, double PaceSecondsPerKm, double SlowerBySecondsPerKm, int? HeartRate, int? HeartRateHigherBy);

public enum FocusKind { RecoverFirst, SortThePain, StartSlower, LongerLongRuns, EasierLongRuns, RacePaceOnTiredLegs, KeepEasyEasy, Hills, Regularity, CheckTheTarget, EvenReps, KeepGoing }

/// <summary>One timed effort before the race. Only a hard one can show that a target was out of reach.</summary>
public sealed record PriorEffort(Effort Effort, bool IsHard);

/// <summary>What's known about the weeks before the run and what the runner said about it. Anything missing stays null.</summary>
/// <param name="LongRunsKnown">Long runs in the six weeks before that were ticked or uploaded.</param>
/// <param name="LongestKm">The longest of those that was finished.</param>
/// <param name="AnsweredSessions">Planned runs in those weeks the runner answered for, skipped ones included.</param>
/// <param name="HardDaysBefore">Runs in the week before that felt harder than they should, or left the runner sore or ill.</param>
public sealed record RunContext(
    CheckInAnswers? CheckIn = null,
    bool? Finished = null,
    int LongRunsKnown = 0,
    double LongestKm = 0,
    EnduranceStatus Endurance = EnduranceStatus.Unknown,
    int AnsweredSessions = 0,
    int SkippedSessions = 0,
    int HardDaysBefore = 0,
    IReadOnlyList<PriorEffort>? Efforts = null,
    IReadOnlyList<Activity>? EarlierRuns = null,
    bool UseHeartRate = true,
    int? MaxHeartRate = null,
    bool OnlyRunThatDay = true);

/// <summary>
/// What a run shows, what might explain it, what can't be known, and what to work on. Rules only: the same recording and
/// history always give the same answer, no model is asked, and nothing is stored. An explanation needs its own evidence, so
/// a run with none says so. The client puts it into words. Every threshold is a named constant with a test.
/// </summary>
public sealed record RunAnalysis(
    SessionPurpose Purpose,
    bool HasTarget,
    IReadOnlyList<RunSection> Sections,
    PaceShift? Shift,
    IReadOnlyList<RunFact> Facts,
    IReadOnlyList<PossibleCause> Causes,
    IReadOnlyList<UnknownKind> Unknowns,
    GoalEvidence? Goal,
    RunComparison? Previous,
    IReadOnlyList<FocusKind> Focus)
{
    /// <summary>A stretch or an overall pace this close to its reference is on it.</summary>
    public const double OnPaceShare = 0.02;

    /// <summary>A change smaller than this is how anyone runs.</summary>
    public const double ShiftSecondsPerKm = 8;

    /// <summary>Fewer full kilometres than this on either side of a change don't show one.</summary>
    public const int FewestKmEachSide = 2;

    /// <summary>An even pace is a claim of its own: every full stretch has to be this close to the average of them all.</summary>
    public const double EvenShare = 0.03;

    /// <summary>A recording covers a race from this share of its distance.</summary>
    public const double WholeRaceShare = 0.99;

    /// <summary>An opening stretch this much quicker than its target is a fast start.</summary>
    public const double FastStartShare = 0.02;

    /// <summary>Climbing this much more per km than before can slow anyone.</summary>
    public const double ClimbPerKm = 5;

    /// <summary>Slowing with the heart rate no higher than before points to the legs, not the engine.</summary>
    public const int HeartRateHeldBeats = 2;

    /// <summary>Standing still for less than this isn't worth a mention.</summary>
    public const double StoppedSeconds = 60;

    /// <summary>Fewer known long runs than this say nothing about endurance.</summary>
    public const int LongRunsToJudge = 3;

    /// <summary>Skipping this share of planned runs is missed training, once enough were answered for.</summary>
    public const double SkippedShare = 0.3;
    public const int AnsweredToJudge = 8;

    /// <summary>A target within this share of the prediction was supported; within the second it was a stretch.</summary>
    public const double SupportedShare = 0.02;
    public const double StretchShare = 0.05;

    /// <summary>Reps slowing by this share from first to last faded.</summary>
    public const double RepsFadedShare = 0.03;

    /// <summary>A comparison run is within this share of the distance.</summary>
    public const double SimilarDistanceShare = 0.2;

    public const int MostFocus = 3;

    public static RunAnalysis Of(Activity run, SessionAssessment assessment, RunContext context)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(assessment);
        ArgumentNullException.ThrowIfNull(context);

        // Two runs that day: no telling which was the session, so this one is read on its own, without a target. A race with
        // a short jog beside it is still the race.
        var planned = run.PlannedSession;
        if (planned is not null && !context.OnlyRunThatDay && (planned.SessionType != SessionType.Race || run.DistanceKm < planned.DistanceKm / 2)) planned = null;
        var purpose = planned is null ? SessionPurpose.Unstructured : SessionAssessment.PurposeOf(planned);
        var race = purpose == SessionPurpose.Race;
        var steady = planned is null or { Shape: WorkShape.Steady };
        var target = race ? TargetOf(planned!) : null;
        var reliable = steady && IsWhole(run.Splits);

        var sections = reliable ? SectionsOf(run, target, context.UseHeartRate) : [];
        var shift = reliable ? ShiftOf(run.Splits, context.UseHeartRate) : null;
        var facts = FactsOf(run, assessment, purpose, steady, target, sections, shift, context);
        var goal = race ? GoalOf(run, planned!, context.Efforts ?? []) : null;
        var causes = CausesOf(run, planned, race, target, facts, shift, goal, context);
        var unknowns = UnknownsOf(run, race, causes, NeedsExplaining(run, race, target, facts, shift, context), goal, context);
        // Nothing found isn't the same as nothing there: with too little to compare, say so instead of calling it even.
        if (steady && !facts.Any(f => f.Kind is RunFactKind.EvenPace or RunFactKind.PaceVaried or RunFactKind.SlowedDown or RunFactKind.FinishedFaster)) unknowns.Add(UnknownKind.PaceChange);
        return new(purpose, target is not null, sections, shift, facts, causes, unknowns, goal, PreviousOf(run, purpose, steady, context),
            FocusOf(run, assessment, purpose, facts, causes, context));
    }

    private static (double Fastest, double Slowest)? TargetOf(PlannedSessionMatch planned) =>
        (planned.FastestPaceSecondsPerKm ?? planned.GoalPaceSecondsPerKm, planned.SlowestPaceSecondsPerKm ?? planned.GoalPaceSecondsPerKm) is ({ } fast, { } slow)
            && double.IsFinite(fast) && double.IsFinite(slow) && fast > 0 && slow >= fast ? (fast, slow) : null;

    /// <summary>Every kilometre is there, in order, and only the last may be short.</summary>
    private static bool IsWhole(IReadOnlyList<Split> splits) => splits.Count > 0
        && splits.Select((s, i) => s.Number == i + 1 && s.MovingTime > TimeSpan.Zero && s.DistanceMetres > 0 && (s.IsFullKilometre || i == splits.Count - 1)).All(ok => ok);

    /// <summary>How long a stretch is: 5 km in anything long, less in a short run so there's still something to compare.</summary>
    public static int SectionKm(double runKm) => runKm switch { >= 15 => 5, >= 8 => 2, _ => 1 };

    private static List<RunSection> SectionsOf(Activity run, (double Fastest, double Slowest)? target, bool useHeartRate)
    {
        if (run.Splits.Count(s => s.IsFullKilometre) < FewestKmEachSide) return [];
        List<RunSection> sections = [];
        foreach (var group in run.Splits.Chunk(SectionKm(run.DistanceKm)))
        {
            var pace = Pace(group);
            var reference = target ?? (sections.Count == 0 ? null : (sections[0].PaceSecondsPerKm, sections[0].PaceSecondsPerKm));
            var (reading, off) = Read(pace, reference);
            var from = group[0].Number - 1;
            sections.Add(new(from, Math.Round(from + (group.Sum(s => s.DistanceMetres) / 1000), 2), Math.Round(pace, 1),
                useHeartRate ? HeartRateOf(group) : null, ClimbOf(group), reading, off));
        }

        return sections;
    }

    private static (SectionReading, double) Read(double pace, (double Fastest, double Slowest)? reference) => reference switch
    {
        null => (SectionReading.NoReference, 0),
        ({ } fastest, _) when pace < fastest * (1 - OnPaceShare) => (SectionReading.Quicker, Math.Round(fastest - pace)),
        (_, { } slowest) when pace > slowest * (1 + OnPaceShare) => (SectionReading.Slower, Math.Round(pace - slowest)),
        _ => (SectionReading.OnPace, 0),
    };

    /// <summary>
    /// The kilometre where before and after differ most (the split that best explains the run's pace), when they differ
    /// enough. A last bit under a kilometre is left out: a sprint or a walk to the bag drop would decide it.
    /// </summary>
    private static PaceShift? ShiftOf(IReadOnlyList<Split> splits, bool useHeartRate)
    {
        var full = splits.Where(s => s.IsFullKilometre).ToList();
        PaceShift? best = null;
        var strongest = 0d;
        for (var k = FewestKmEachSide; k <= full.Count - FewestKmEachSide; k++)
        {
            var before = full.Take(k).ToList();
            var after = full.Skip(k).ToList();
            var by = Pace(after) - Pace(before);
            var strength = by * by * before.Count * after.Count;
            if (Math.Abs(by) < ShiftSecondsPerKm || strength <= strongest) continue;
            strongest = strength;
            best = new(k, full.Count, Math.Round(Pace(before), 1), Math.Round(Pace(after), 1), Math.Round(by),
                useHeartRate ? HeartRateOf(before) : null, useHeartRate ? HeartRateOf(after) : null, PerKm(before), PerKm(after));
        }

        return best;

        static double? PerKm(List<Split> part) => ClimbOf(part) is { } climb ? Math.Round(climb / part.Count, 1) : null;
    }

    private static double Pace(IReadOnlyCollection<Split> part) => part.Sum(s => s.MovingTime.TotalSeconds) / (part.Sum(s => s.DistanceMetres) / 1000);

    private static int? HeartRateOf(IReadOnlyCollection<Split> part) => part.All(s => s.AverageHeartRate is > 0)
        ? (int)Math.Round(part.Sum(s => s.AverageHeartRate!.Value * s.MovingTime.TotalSeconds) / part.Sum(s => s.MovingTime.TotalSeconds)) : null;

    private static double? ClimbOf(IReadOnlyCollection<Split> part) => part.All(s => s.ElevationChangeMetres is not null)
        ? Math.Round(part.Sum(s => s.ElevationChangeMetres!.Value)) : null;

    private static List<RunFact> FactsOf(Activity run, SessionAssessment assessment, SessionPurpose purpose, bool steady, (double Fastest, double Slowest)? target,
        List<RunSection> sections, PaceShift? shift, RunContext context)
    {
        List<RunFact> facts = [];
        var race = purpose == SessionPurpose.Race;
        if (target is { } aim)
        {
            // Quicker than the target isn't on it. It only went well if the pace lasted the distance.
            var (reading, off) = Read(run.PaceSecondsPerKm, aim);
            if (reading == SectionReading.OnPace) facts.Add(new(RunFactKind.OnTargetPace, FactTone.Good, Math.Round(run.PaceSecondsPerKm, 1)));
            else if (reading == SectionReading.Quicker)
                facts.Add(new(RunFactKind.QuickerThanTarget, context.Finished != false && run.DistanceKm >= run.PlannedSession!.DistanceKm * WholeRaceShare ? FactTone.Good : FactTone.Neutral, off));
            if (sections.Count > 1 && sections[0].PaceSecondsPerKm <= aim.Fastest * (1 - FastStartShare))
                facts.Add(new(RunFactKind.StartedFast, FactTone.Watch, Math.Round(aim.Fastest - sections[0].PaceSecondsPerKm)));
        }

        if (steady && sections.Count > 0)
        {
            var easy = purpose is SessionPurpose.Easy or SessionPurpose.EasyWithStrides;
            if (shift is { SlowerBySecondsPerKm: > 0 and var by }) facts.Add(new(RunFactKind.SlowedDown, easy ? FactTone.Neutral : FactTone.Watch, by));
            else if (shift is { SlowerBySecondsPerKm: < 0 and var quicker }) facts.Add(new(RunFactKind.FinishedFaster, easy ? FactTone.Neutral : FactTone.Good, -quicker));
            else if (EvennessOf(run.Splits, sections) is { } pacing) facts.Add(pacing);
        }

        // A race is meant to push the heart rate up, so drift says nothing about how well it was run. Drift compares pace per
        // heartbeat, so once the pace has dropped it repeats that, and calling it a climbing heart rate would be wrong.
        if (!race && context.UseHeartRate && shift is not { SlowerBySecondsPerKm: > 0 } && run.Review().HeartRateDriftPercent is { } drift)
            facts.Add(drift <= HeartRateZones.NotableDriftPercent ? new(RunFactKind.HeartRateHeld, FactTone.Good, Math.Round(drift, 1))
                : new(RunFactKind.HeartRateClimbed, purpose == SessionPurpose.LongRun ? FactTone.Watch : FactTone.Neutral, Math.Round(drift, 1)));

        if (RepsSlowedBy(run, assessment) is { } slowed)
            facts.Add(slowed.Share >= RepsFadedShare ? new(RunFactKind.RepsFaded, FactTone.Watch, Math.Round(slowed.Seconds)) : new(RunFactKind.RepsHeld, FactTone.Good));

        var stopped = (run.ElapsedTime - run.MovingTime).TotalSeconds;
        if ((race || steady) && stopped >= StoppedSeconds) facts.Add(new(RunFactKind.StoppedOnTheWay, FactTone.Neutral, Math.Round(stopped)));
        return facts;
    }

    /// <summary>
    /// A run without one clear change: even when every full stretch is close to the average, up and down when one isn't.
    /// Null with too few full kilometres to have shown a change, because then nobody knows.
    /// </summary>
    private static RunFact? EvennessOf(IReadOnlyList<Split> splits, List<RunSection> sections)
    {
        if (splits.Count(s => s.IsFullKilometre) < 2 * FewestKmEachSide) return null;
        var full = sections.Count > 1 && sections[^1].ToKm - sections[^1].FromKm < sections[0].ToKm - sections[0].FromKm - 0.01 ? sections.SkipLast(1).ToList() : sections;
        var average = Pace([.. splits.Where(s => s.IsFullKilometre)]);
        return full.All(s => Math.Abs(s.PaceSecondsPerKm - average) <= average * EvenShare)
            ? new(RunFactKind.EvenPace, FactTone.Good)
            : new(RunFactKind.PaceVaried, FactTone.Neutral, Math.Round(full.Max(s => s.PaceSecondsPerKm) - full.Min(s => s.PaceSecondsPerKm)));
    }

    /// <summary>First against last of the reps the assessment could time. Only repeats of one length and pace compare.</summary>
    private static (double Seconds, double Share)? RepsSlowedBy(Activity run, SessionAssessment assessment)
    {
        if (run.WorkoutExecution is not { } execution || assessment.Alignment == AssessmentAlignment.Unavailable) return null;
        var reps = assessment.Stages
            .Where(s => s.Purpose == StagePurpose.Work && s.Observation is StageObservation.WithinGuide or StageObservation.FasterThanGuide or StageObservation.SlowerThanGuide)
            .Select(s => execution.Stages.FirstOrDefault(e => e.Number == s.Number)).OfType<StageExecution>().ToList();
        if (reps.Count < 3 || reps.Any(r => r.PaceSecondsPerKm is null || r.PlannedMetres != reps[0].PlannedMetres || r.PlannedSeconds != reps[0].PlannedSeconds
            || r.FastestSecondsPerKm != reps[0].FastestSecondsPerKm)) return null;
        var by = reps[^1].PaceSecondsPerKm!.Value - reps[0].PaceSecondsPerKm!.Value;
        return (by, by / reps[0].PaceSecondsPerKm!.Value);
    }

    /// <summary>Explanations are for something that went off course. A run that went to plan doesn't need any.</summary>
    private static bool NeedsExplaining(Activity run, bool race, (double Fastest, double Slowest)? target, List<RunFact> facts, PaceShift? shift, RunContext context) =>
        facts.Any(f => f is { Tone: FactTone.Watch, Kind: RunFactKind.SlowedDown or RunFactKind.HeartRateClimbed or RunFactKind.RepsFaded })
        || (race && (context.Finished == false || (target is { } aim && run.PaceSecondsPerKm > aim.Slowest * (1 + OnPaceShare))));

    private static List<PossibleCause> CausesOf(Activity run, PlannedSessionMatch? planned, bool race, (double Fastest, double Slowest)? target,
        List<RunFact> facts, PaceShift? shift, GoalEvidence? goal, RunContext context)
    {
        List<PossibleCause> causes = [];
        // What the runner said about their body counts whatever the watch shows.
        if (context.CheckIn is { Pain: PainLevel.ChangedRunning }) causes.Add(new(CauseKind.Pain));
        if (!NeedsExplaining(run, race, target, facts, shift, context)) return causes;
        if (context.CheckIn is { Ill: true }) causes.Add(new(CauseKind.Unwell));

        var slowed = shift is { SlowerBySecondsPerKm: > 0 };
        if (slowed && facts.FirstOrDefault(f => f.Kind == RunFactKind.StartedFast) is { } fast) causes.Add(new(CauseKind.Pacing, fast.Value));
        if (slowed && shift is { ClimbPerKmBefore: { } before, ClimbPerKmAfter: { } after } && after - before >= ClimbPerKm) causes.Add(new(CauseKind.Climbing, after, before));

        var lateHalf = shift is not null && shift.FromKm >= run.DistanceKm / 2;
        if (slowed && lateHalf && (context.CheckIn is { Cramps: true }
            || shift is { HeartRateBefore: { } hrBefore, HeartRateAfter: { } hrAfter } && hrAfter <= hrBefore + HeartRateHeldBeats))
            causes.Add(new(CauseKind.TiredLegs, shift!.HeartRateBefore, shift.HeartRateAfter));

        if (slowed && lateHalf && context.LongRunsKnown >= LongRunsToJudge)
        {
            var needed = race ? Durability.LongEnoughFor(planned!.DistanceKm) : run.DistanceKm * (1 - SimilarDistanceShare);
            var endurance = race ? Durability.Matters(PlanProfile.Categorise(Distance.FromKilometres(planned!.DistanceKm))) : run.DistanceKm >= 10;
            if (endurance && context.LongestKm < needed) causes.Add(new(CauseKind.Endurance, context.LongestKm, Math.Round(needed, 1)));
            else if (endurance && context.Endurance == EnduranceStatus.Fading) causes.Add(new(CauseKind.LongRunsFading));
        }

        if (context.AnsweredSessions >= AnsweredToJudge && context.SkippedSessions >= context.AnsweredSessions * SkippedShare)
            causes.Add(new(CauseKind.MissedTraining, context.SkippedSessions, context.AnsweredSessions));
        if (context.HardDaysBefore > 0) causes.Add(new(CauseKind.TiredBeforehand, context.HardDaysBefore));
        if (goal is { Kind: GoalEvidenceKind.Stretch or GoalEvidenceKind.TooQuick }) causes.Add(new(CauseKind.Target));
        return causes;
    }

    private static List<UnknownKind> UnknownsOf(Activity run, bool race, List<PossibleCause> causes, bool explaining, GoalEvidence? goal, RunContext context)
    {
        if (!explaining) return [];
        List<UnknownKind> unknown = [UnknownKind.WeatherFuelAndSleep];
        if (!context.UseHeartRate || run.AverageHeartRate is null) unknown.Add(UnknownKind.HeartRate);
        if (run.Splits.Any(s => s.ElevationChangeMetres is null)) unknown.Add(UnknownKind.Elevation);
        if (context.LongRunsKnown < LongRunsToJudge && !causes.Any(c => c.Kind == CauseKind.MissedTraining)) unknown.Add(UnknownKind.RecentTraining);
        if (context.CheckIn?.Effort is null) unknown.Add(UnknownKind.HowItFelt);
        if (race && goal is { Kind: GoalEvidenceKind.NotEnoughEvidence }) unknown.Add(UnknownKind.RaceTarget);
        return unknown;
    }

    /// <summary>
    /// A quick enough run proves a target was in reach. Only a hard one (a race, a time trial, or one the runner rated
    /// flat out) can suggest it wasn't: an easy run is slow on purpose.
    /// </summary>
    private static GoalEvidence GoalOf(Activity run, PlannedSessionMatch planned, IReadOnlyList<PriorEffort> efforts)
    {
        var notEnough = new GoalEvidence(GoalEvidenceKind.NotEnoughEvidence);
        if (planned.GoalPaceSecondsPerKm is not ({ } pace and > 0) || planned.DistanceKm <= 0) return notEnough;
        var race = Distance.FromKilometres(planned.DistanceKm);
        var goal = pace * planned.DistanceKm;
        var shortest = PlanProfile.Categorise(race) is DistanceCategory.Marathon or DistanceCategory.Ultra or DistanceCategory.LongUltra
            ? GoalCheck.FarEnoughForAMarathonKm * 1000 : Fitness.ShortestEffortMetres;
        var predicted = efforts.Where(e => e.Effort.DistanceMetres >= shortest)
            .Select(e => (Prior: e, Seconds: Fitness.Estimate(race, run.LocalDate, [e.Effort])?.TotalSeconds))
            .Where(p => p.Seconds is not null).OrderBy(p => p.Seconds).ToList();
        if (predicted.Count == 0) return notEnough;
        if (predicted[0].Seconds <= goal * (1 + SupportedShare)) return Of(GoalEvidenceKind.Supported, predicted[0]);
        var hard = predicted.Where(p => p.Prior.IsHard).ToList();
        return hard.Count == 0 ? notEnough
            : Of(hard[0].Seconds <= goal * (1 + StretchShare) ? GoalEvidenceKind.Stretch : GoalEvidenceKind.TooQuick, hard[0]);

        static GoalEvidence Of(GoalEvidenceKind kind, (PriorEffort Prior, double? Seconds) best) =>
            new(kind, best.Seconds, best.Prior.Effort.Date, best.Prior.Effort.DistanceMetres, best.Prior.Effort.Elapsed.TotalSeconds);
    }

    /// <summary>Average pace only compares between runs held at one effort, so workouts are left out.</summary>
    private static RunComparison? PreviousOf(Activity run, SessionPurpose purpose, bool steady, RunContext context)
    {
        if (!steady) return null;
        var previous = (context.EarlierRuns ?? [])
            .Where(r => r.Id != run.Id && r.LocalDate < run.LocalDate && r.Kind == run.Kind
                && Math.Abs(r.DistanceKm - run.DistanceKm) <= run.DistanceKm * SimilarDistanceShare
                && (r.PlannedSession is null ? purpose == SessionPurpose.Unstructured
                    : r.PlannedSession.Shape == WorkShape.Steady && SessionAssessment.PurposeOf(r.PlannedSession) == purpose))
            .MaxBy(r => r.LocalDate);
        if (previous is null) return null;
        var heart = context.UseHeartRate ? previous.AverageHeartRate : null;
        return new(previous.LocalDate, Math.Round(previous.DistanceKm, 2), Math.Round(previous.PaceSecondsPerKm, 1),
            Math.Round(run.PaceSecondsPerKm) - Math.Round(previous.PaceSecondsPerKm), heart, heart is { } then && run.AverageHeartRate is { } now ? now - then : null);
    }

    private static List<FocusKind> FocusOf(Activity run, SessionAssessment assessment, SessionPurpose purpose, List<RunFact> facts, List<PossibleCause> causes, RunContext context)
    {
        List<FocusKind> focus = [];
        var race = purpose == SessionPurpose.Race;
        if (causes.Any(c => c.Kind == CauseKind.Pain)) focus.Add(FocusKind.SortThePain);
        if (race || causes.Any(c => c.Kind is CauseKind.Unwell or CauseKind.TiredBeforehand)) focus.Add(FocusKind.RecoverFirst);
        if (causes.Any(c => c.Kind == CauseKind.Pacing)) focus.Add(FocusKind.StartSlower);
        if (causes.Any(c => c.Kind == CauseKind.Endurance)) focus.Add(FocusKind.LongerLongRuns);
        if (causes.Any(c => c.Kind == CauseKind.LongRunsFading)) focus.Add(FocusKind.EasierLongRuns);
        if (causes.Any(c => c.Kind == CauseKind.MissedTraining)) focus.Add(FocusKind.Regularity);
        if (race && causes.Any(c => c.Kind == CauseKind.TiredLegs)) focus.Add(FocusKind.RacePaceOnTiredLegs);
        if (causes.Any(c => c.Kind == CauseKind.Target)) focus.Add(FocusKind.CheckTheTarget);
        if (causes.Any(c => c.Kind == CauseKind.Climbing)) focus.Add(FocusKind.Hills);
        if (facts.Any(f => f.Kind == RunFactKind.RepsFaded)) focus.Add(FocusKind.EvenReps);
        if (purpose is SessionPurpose.Easy or SessionPurpose.EasyWithStrides or SessionPurpose.LongRun
            && (facts.Any(f => f is { Kind: RunFactKind.HeartRateClimbed, Tone: FactTone.Watch })
                || RunRating.Rate(run, assessment, context.MaxHeartRate, context.UseHeartRate).Checks.Any(c => c is { Kind: RunCheckKind.Pace or RunCheckKind.HeartRate, Result: RunCheckResult.Watch })))
            focus.Add(FocusKind.KeepEasyEasy);
        if (focus.Count == 0) focus.Add(FocusKind.KeepGoing);
        return [.. focus.Take(MostFocus)];
    }
}
