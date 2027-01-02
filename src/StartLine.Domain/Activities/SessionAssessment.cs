using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Activities;

public enum SessionPurpose { Easy, EasyWithStrides, LongRun, Steady, Threshold, RacePace, Intervals, Hills, Progression, Race, Unstructured }
public enum SessionCompletion { PlannedVolumeRecorded, ShorterThanPlanned, Unknown }
public enum SessionExecution { WithinGuide, AboveEasyGuide, FasterThanGuide, SlowerThanGuide, NeedsRunnerCheck, NotAssessed }
/// <summary>Execution confidence. Recorded is reserved for independently verified evidence; current inferred windows never emit it.</summary>
public enum AssessmentConfidence { Recorded, Estimated, Unknown }
public enum AssessmentAlignment { WholeRecording, Inferred, Unavailable }
public enum StagePurpose { Main, Work, Stride, Recovery, WarmUp, CoolDown, Unknown }
public enum StageObservation { WithinGuide, AboveEasyGuide, FasterThanGuide, SlowerThanGuide, NotPaceAssessed, Unavailable }

/// <summary>Why a part has no pace comparison. None when it has one.</summary>
public enum StageLimit { None, SupportingPart, ShortEffort, PartlyRecorded, NoGuide, EffortOnly, NoPace, NotCompared }

/// <summary>
/// A description of one estimated window, never evidence that a prescribed rep was completed. When the observation is
/// a comparison, Limit is None; otherwise Limit says why this part was not compared.
/// </summary>
public sealed record StageAssessment(int Number, StagePurpose Purpose, StageObservation Observation, AssessmentConfidence Confidence,
    StageLimit Limit = StageLimit.None);

/// <summary>
/// Read-time interpretation of a frozen prescription and recording. Recorded volume, execution and confidence are
/// separate. Current recordings contain no lap alignment, so every pace observation is an estimate. Sustained work
/// repetitions are compared one by one with their frozen guide; a session summary from repetitions needs every work
/// repetition compared, so one fast rep never stands in for the rest. Short efforts, strides and recoveries stay
/// ungraded. This does not change saved evidence, completion answers or coaching calls.
/// </summary>
public sealed record SessionAssessment(
    SessionPurpose Purpose,
    SessionCompletion Completion,
    SessionExecution Execution,
    AssessmentConfidence Confidence,
    AssessmentAlignment Alignment,
    double? ObservedPaceSecondsPerKm,
    double? GuideFastestSecondsPerKm,
    double? GuideSlowestSecondsPerKm,
    IReadOnlyList<StageAssessment> Stages)
{
    public const double VolumeTolerance = 0.05;
    public const int MinimumContinuousSeconds = 180;
    public const int ShortEffortSeconds = 45;
    public const double PaceToleranceFraction = 0.05;
    public const int MinimumPaceToleranceSeconds = 5;
    public const double FrozenGuideRoundingSeconds = 0.500001;
    /// <summary>A work repetition is compared only when the recording covers nearly all of its estimated window.</summary>
    public const double MinimumWorkCoverage = 0.9;

    public static SessionAssessment Assess(Activity activity, bool allowWindows = true)
    {
        ArgumentNullException.ThrowIfNull(activity);
        var planned = activity.PlannedSession;
        if (planned is null || !allowWindows) return Unavailable(planned is null ? SessionPurpose.Unstructured : PurposeOf(planned));

        var purpose = PurposeOf(planned);
        var trial = WorkoutExecution.WithTrial(activity);
        var observed = (trial?.Execution ?? activity.WorkoutExecution)?.Stages;
        var steps = MeasuredSteps(planned, observed, purpose);
        if (steps is null) return Unavailable(purpose);
        var completion = CompletionOf(activity, planned, steps);

        var stages = new List<StageAssessment>();
        var candidates = new List<(int Index, double Pace, PaceRange Guide, bool Easy)>();
        var work = new List<(int Index, PaceRange Guide)>();
        var workParts = 0;
        for (var i = 0; i < steps.Count; i++)
        {
            var (step, repeated) = steps[i];
            var window = observed![i];
            // In a time trial only the trial is measured. What came before and after it was there to support it.
            var support = trial is { } t && window.Number != t.Trial;
            var role = support && step.Kind == StepKind.Run ? window.Number < trial!.Value.Trial ? StagePurpose.WarmUp : StagePurpose.CoolDown : RoleOf(step, purpose);
            var usable = double.IsFinite(window.MovingSeconds) && window.MovingSeconds >= MinimumContinuousSeconds
                && window.PaceSecondsPerKm is { } pace && double.IsFinite(pace) && pace > 0;
            var guided = step.Pace is { } band && ValidGuide(band);
            var easy = IsEasy(step, purpose);
            // Sustained work in repetitions (or any interval work) is compared rep by rep, as an estimate. Hills keep
            // effort guidance and strides stay relaxed; recoveries are never work.
            var repWork = step.Kind == StepKind.Run && role == StagePurpose.Work && (repeated || purpose == SessionPurpose.Intervals)
                && purpose is SessionPurpose.Threshold or SessionPurpose.RacePace or SessionPurpose.Steady or SessionPurpose.Intervals
                    or SessionPurpose.LongRun;
            if (repWork) workParts++;
            var canCompareRep = repWork && guided && usable && !IsShort(step) && window.Coverage >= MinimumWorkCoverage;
            var canObserve = canCompareRep || !support && step.Kind == StepKind.Run && !repeated && !IsShort(step) && usable && guided
                && purpose is not (SessionPurpose.Hills or SessionPurpose.Intervals or SessionPurpose.Unstructured);
            // Stage paces use moving time; a race reference uses elapsed time below. Do not give the same race two
            // conflicting target badges from those different clocks.
            var compared = canObserve && purpose != SessionPurpose.Race;
            var observation = compared ? Observe(window.PaceSecondsPerKm!.Value, step.Pace!, easy) : StageObservation.NotPaceAssessed;
            stages.Add(new(i + 1, role, observation, window.Coverage > 0 ? AssessmentConfidence.Estimated : AssessmentConfidence.Unknown,
                compared ? StageLimit.None : LimitOf(step, window, role, purpose, guided)));
            if (canCompareRep) work.Add((i, step.Pace!));
            else if (canObserve) candidates.Add((i, window.PaceSecondsPerKm!.Value, step.Pace!, easy));
        }

        if (candidates.Count == 0 && work.Count > 0 && workParts > 0
            && purpose is SessionPurpose.Threshold or SessionPurpose.RacePace or SessionPurpose.Steady or SessionPurpose.Intervals)
            return RepetitionSummary(purpose, completion, observed!, stages, work, workParts);

        // A single whole-run stage has no inferred internal boundary. Its intent still cannot be proven by GPS pace.
        var alignment = steps.Count == 1 && steps[0].Step.Kind == StepKind.Run
            && observed![0].RecordedMetres >= activity.DistanceMetres * (1 - VolumeTolerance)
            && observed[0].MovingSeconds >= activity.MovingTime.TotalSeconds * (1 - VolumeTolerance)
            ? AssessmentAlignment.WholeRecording : AssessmentAlignment.Inferred;
        if (candidates.Count == 0)
            return new(purpose, completion, SessionExecution.NeedsRunnerCheck, AssessmentConfidence.Unknown, alignment, null, null, null, stages);

        if (purpose == SessionPurpose.Progression)
        {
            // Progression is a sequence of sustained sections. A good finish cannot stand in for the earlier work.
            var mainCount = steps.Count(s => s.Step.Kind == StepKind.Run && !s.Repeated && !IsShort(s.Step));
            var transitions = candidates.Zip(candidates.Skip(1)).ToList();
            var progressiveGuides = transitions.Count > 0
                && transitions.All(t => t.Second.Guide.Fastest.SecondsPerKilometre <= t.First.Guide.Fastest.SecondsPerKilometre
                    && t.Second.Guide.Slowest.SecondsPerKilometre <= t.First.Guide.Slowest.SecondsPerKilometre)
                && transitions.Any(t => t.Second.Guide.Fastest.SecondsPerKilometre < t.First.Guide.Fastest.SecondsPerKilometre
                    || t.Second.Guide.Slowest.SecondsPerKilometre < t.First.Guide.Slowest.SecondsPerKilometre);
            var completeSequence = candidates.Count >= 2 && candidates.Count == mainCount && progressiveGuides;
            var allWithin = completeSequence && candidates.All(c => stages[c.Index].Observation == StageObservation.WithinGuide);
            return new(purpose, completion, allWithin ? SessionExecution.WithinGuide : SessionExecution.NeedsRunnerCheck,
                completeSequence ? AssessmentConfidence.Estimated : AssessmentConfidence.Unknown, alignment, null, null, null, stages);
        }

        if (purpose == SessionPurpose.Race && alignment != AssessmentAlignment.WholeRecording)
            return new(purpose, completion, SessionExecution.NeedsRunnerCheck, AssessmentConfidence.Unknown, alignment, null, null, null, stages);

        var main = candidates.OrderBy(c => c.Easy).ThenByDescending(c => observed![c.Index].MovingSeconds).First();
        var mainPace = purpose == SessionPurpose.Race
            ? activity.ElapsedTime.TotalSeconds / activity.DistanceKm : main.Pace;
        var result = Observe(mainPace, main.Guide, main.Easy);
        var dualPurposeLongRun = trial is null && planned.SessionType is (SessionType.LongRunFastFinish or SessionType.LongRunRacePace);
        var execution = dualPurposeLongRun && (!candidates.Any(c => c.Easy) || !candidates.Any(c => !c.Easy)
                || candidates.Any(c => stages[c.Index].Observation != StageObservation.WithinGuide))
            ? SessionExecution.NeedsRunnerCheck : ExecutionOf(result);
        return new(purpose, completion, execution, AssessmentConfidence.Estimated, alignment, Math.Round(mainPace, 1),
            main.Guide.Fastest.SecondsPerKilometre, main.Easy ? null : main.Guide.Slowest.SecondsPerKilometre, stages);
    }

    /// <summary>
    /// A summary of repeated work considers every work repetition. It needs all of them compared: otherwise the parts
    /// stay visible and the runner checks. Faster is descriptive, never a stronger success. Mixed results need a check.
    /// </summary>
    private static SessionAssessment RepetitionSummary(SessionPurpose purpose, SessionCompletion completion,
        IReadOnlyList<StageExecution> observed, List<StageAssessment> stages, List<(int Index, PaceRange Guide)> work, int workParts)
    {
        var results = work.Select(w => stages[w.Index].Observation).ToList();
        var execution = work.Count < workParts ? SessionExecution.NeedsRunnerCheck
            : results.All(r => r == StageObservation.WithinGuide) ? SessionExecution.WithinGuide
            : results.Contains(StageObservation.FasterThanGuide) && results.Contains(StageObservation.SlowerThanGuide) ? SessionExecution.NeedsRunnerCheck
            : results.Contains(StageObservation.SlowerThanGuide) ? SessionExecution.SlowerThanGuide
            : SessionExecution.FasterThanGuide;

        // The work's combined pace: all compared work time over all compared work distance, not the fastest rep.
        var seconds = work.Sum(w => observed[w.Index].MovingSeconds);
        var metres = work.Sum(w => observed[w.Index].RecordedMetres);
        double? pace = metres > 0 && double.IsFinite(seconds) ? Math.Round(seconds / (metres / 1000), 1) : null;
        var guide = work[0].Guide;
        var oneGuide = work.All(w => w.Guide.Fastest.SecondsPerKilometre == guide.Fastest.SecondsPerKilometre
            && w.Guide.Slowest.SecondsPerKilometre == guide.Slowest.SecondsPerKilometre);
        return new(purpose, completion, execution, AssessmentConfidence.Estimated, AssessmentAlignment.Inferred,
            oneGuide ? pace : null, oneGuide ? guide.Fastest.SecondsPerKilometre : null, oneGuide ? guide.Slowest.SecondsPerKilometre : null, stages);
    }

    private static StageLimit LimitOf(SessionStep step, StageExecution window, StagePurpose role, SessionPurpose purpose, bool guided)
    {
        if (step.Kind != StepKind.Run || role == StagePurpose.Stride) return StageLimit.SupportingPart;
        if (purpose == SessionPurpose.Hills) return StageLimit.EffortOnly;
        if (!guided) return StageLimit.NoGuide;
        if (!double.IsFinite(window.Coverage) || window.Coverage < MinimumWorkCoverage) return StageLimit.PartlyRecorded;
        if (window.PaceSecondsPerKm is not { } pace || !double.IsFinite(pace) || pace <= 0) return StageLimit.NoPace;
        var plannedSeconds = window.PlannedSeconds ?? window.PlannedMetres / 1000 * step.Pace!.Slowest.SecondsPerKilometre;
        if (IsShort(step) || plannedSeconds < MinimumContinuousSeconds || !(window.MovingSeconds >= MinimumContinuousSeconds))
            return StageLimit.ShortEffort;
        return StageLimit.NotCompared;
    }

    /// <summary>Several candidate runs or insufficient recording detail never become a pass.</summary>
    public static SessionAssessment Unavailable(SessionPurpose purpose) =>
        new(purpose, SessionCompletion.Unknown, SessionExecution.NotAssessed, AssessmentConfidence.Unknown,
            AssessmentAlignment.Unavailable, null, null, null, []);

    private static SessionCompletion CompletionOf(Activity activity, PlannedSessionMatch planned, IReadOnlyList<MeasuredStep> steps)
    {
        // Legacy kilometre totals may have been estimated from timed work. Without valid measured steps we cannot
        // establish which volume was prescribed, so that estimate must not become a completion claim.
        if (steps.Count == 0) return SessionCompletion.Unknown;

        // A wholly timed prescription uses recorded time, not its estimated kilometre equivalent. Recoveries may be
        // stationary, so active time and total elapsed volume are checked separately; neither proves individual reps.
        if (steps.Count > 0 && steps.All(s => s.Step.Duration is not null && s.Step.DistanceKm is null))
        {
            var elapsed = steps.Sum(s => s.Step.Duration!.Value.TotalSeconds);
            var active = steps.Where(s => s.Step.Kind != StepKind.Recover).Sum(s => s.Step.Duration!.Value.TotalSeconds);
            return activity.MovingTime.TotalSeconds >= active * (1 - VolumeTolerance)
                && activity.ElapsedTime.TotalSeconds >= elapsed * (1 - VolumeTolerance)
                ? SessionCompletion.PlannedVolumeRecorded : SessionCompletion.ShorterThanPlanned;
        }

        // Mixed prescriptions already include an estimate for their timed parts in the displayed total. Compare the
        // displayed distance once; never add that estimated distance to the timed volume again.
        if (!double.IsFinite(planned.DistanceKm) || planned.DistanceKm <= 0) return SessionCompletion.Unknown;
        return activity.DistanceKm >= planned.DistanceKm * (1 - VolumeTolerance)
            ? SessionCompletion.PlannedVolumeRecorded : SessionCompletion.ShorterThanPlanned;
    }

    private static bool IsShort(SessionStep step) => step.Duration is { TotalSeconds: < ShortEffortSeconds }
        || step.DistanceKm is { } km && step.Pace is { } pace && km * pace.Slowest.SecondsPerKilometre < ShortEffortSeconds;

    private static bool IsEasy(SessionStep step, SessionPurpose purpose) => step.Zone is PaceZone.Easy or PaceZone.Recovery
        || purpose is SessionPurpose.Easy or SessionPurpose.EasyWithStrides;

    private static StagePurpose RoleOf(SessionStep step, SessionPurpose purpose) => step.Kind switch
    {
        StepKind.WarmUp => StagePurpose.WarmUp,
        StepKind.CoolDown => StagePurpose.CoolDown,
        StepKind.Recover => StagePurpose.Recovery,
        StepKind.Run when IsShort(step) && purpose == SessionPurpose.EasyWithStrides => StagePurpose.Stride,
        StepKind.Run when IsEasy(step, purpose) => StagePurpose.Main,
        StepKind.Run => StagePurpose.Work,
        _ => StagePurpose.Unknown,
    };

    private static bool ValidGuide(PaceRange guide) => double.IsFinite(guide.Fastest.SecondsPerKilometre)
        && double.IsFinite(guide.Slowest.SecondsPerKilometre) && guide.Fastest.SecondsPerKilometre > 0
        && guide.Slowest.SecondsPerKilometre >= guide.Fastest.SecondsPerKilometre;

    private static StageObservation Observe(double pace, PaceRange guide, bool easy)
    {
        var fast = guide.Fastest.SecondsPerKilometre;
        var slow = guide.Slowest.SecondsPerKilometre;
        if (pace < fast - Math.Max(MinimumPaceToleranceSeconds, fast * PaceToleranceFraction))
            return easy ? StageObservation.AboveEasyGuide : StageObservation.FasterThanGuide;
        // Easy guidance is a speed ceiling, not a minimum speed: slower easy running is not a missed target.
        if (!easy && pace > slow + Math.Max(MinimumPaceToleranceSeconds, slow * PaceToleranceFraction)) return StageObservation.SlowerThanGuide;
        return StageObservation.WithinGuide;
    }

    private static SessionExecution ExecutionOf(StageObservation observation) => observation switch
    {
        StageObservation.WithinGuide => SessionExecution.WithinGuide,
        StageObservation.AboveEasyGuide => SessionExecution.AboveEasyGuide,
        StageObservation.FasterThanGuide => SessionExecution.FasterThanGuide,
        StageObservation.SlowerThanGuide => SessionExecution.SlowerThanGuide,
        _ => SessionExecution.NotAssessed,
    };

    internal static SessionPurpose PurposeOf(PlannedSessionMatch planned) => planned.SessionType switch
    {
        SessionType.Easy or SessionType.Recovery => SessionPurpose.Easy,
        SessionType.EasyWithStrides or SessionType.Shakeout => SessionPurpose.EasyWithStrides,
        SessionType.LongRun or SessionType.LongRunFastFinish or SessionType.LongRunRacePace or SessionType.MediumLongRun => SessionPurpose.LongRun,
        SessionType.Tempo => planned.WorkZone is PaceZone.Easy or PaceZone.LongRun ? SessionPurpose.Steady : SessionPurpose.Threshold,
        SessionType.RacePace => planned.WorkZone is PaceZone.Easy or PaceZone.LongRun ? SessionPurpose.Steady : SessionPurpose.RacePace,
        SessionType.Intervals or SessionType.CruiseIntervals or SessionType.Fartlek => SessionPurpose.Intervals,
        SessionType.Hills => SessionPurpose.Hills,
        SessionType.ProgressionRun => SessionPurpose.Progression,
        SessionType.Race => SessionPurpose.Race,
        _ => SessionPurpose.Unstructured,
    };

    private readonly record struct MeasuredStep(SessionStep Step, bool Repeated);

    private static List<MeasuredStep>? MeasuredSteps(PlannedSessionMatch planned, IReadOnlyList<StageExecution>? observed, SessionPurpose purpose)
    {
        // Steps are transient import inputs. The persisted execution already froze each window's prescription;
        // interpreting that same snapshot on upload and reload also supports recordings imported before this policy.
        if (observed is null || observed.Count is 0 or > WorkoutExecution.MaximumStages) return null;
        var separatedWork = observed.Any(stage => stage.Kind == StepKind.Recover);
        var ambiguousWork = purpose is not (SessionPurpose.LongRun or SessionPurpose.Progression or SessionPurpose.EasyWithStrides)
            && observed.Count(stage => stage.Kind == StepKind.Run) > 1;
        var result = new List<MeasuredStep>();
        foreach (var window in observed)
        {
            if (window.Number != result.Count + 1 || !Enum.IsDefined(window.Kind) || window.Kind == StepKind.Repeat
                || (window.PlannedMetres is null) == (window.PlannedSeconds is null)
                || window.PlannedMetres is { } metres && (!double.IsFinite(metres) || metres <= 0)
                || window.PlannedSeconds is { } seconds && (!double.IsFinite(seconds) || seconds <= 0 || seconds >= TimeSpan.MaxValue.TotalSeconds))
                return null;
            var guide = window.FastestSecondsPerKm is { } fast && window.SlowestSecondsPerKm is { } slow
                && double.IsFinite(fast) && double.IsFinite(slow) && fast > 0 && slow >= fast
                ? new PaceRange(Pace.FromSecondsPerKilometre(fast), Pace.FromSecondsPerKilometre(slow)) : null;
            var easy = purpose is SessionPurpose.Easy or SessionPurpose.EasyWithStrides
                || MatchesGuide(guide, planned.EasyFastestPaceSecondsPerKm, planned.EasySlowestPaceSecondsPerKm)
                || purpose == SessionPurpose.LongRun
                    && (planned.SessionType is SessionType.LongRun or SessionType.MediumLongRun
                        || planned.EasyFastestPaceSecondsPerKm is null && planned.EasySlowestPaceSecondsPerKm is null
                            && planned.Zone is null or PaceZone.Easy or PaceZone.Recovery or PaceZone.LongRun
                            && MatchesGuide(guide, planned.FastestPaceSecondsPerKm, planned.SlowestPaceSecondsPerKm));
            var step = new SessionStep(window.Kind, DistanceKm: window.PlannedMetres / 1000,
                Duration: window.PlannedSeconds is { } duration ? TimeSpan.FromSeconds(duration) : null,
                Zone: easy ? PaceZone.Easy : planned.WorkZone, Pace: guide);
            // Separate or repeated work cannot gain strict grades just because repeat containers were flattened.
            // The initial easy base on a strides day remains its own continuous work.
            var repeated = planned.Shape == WorkShape.Reps || ambiguousWork
                || purpose == SessionPurpose.EasyWithStrides && result.Any(s => s.Step.Kind == StepKind.Run)
                || separatedWork && purpose != SessionPurpose.EasyWithStrides;
            result.Add(new(step, repeated));
        }
        return result;
    }

    private static bool MatchesGuide(PaceRange? guide, double? fast, double? slow) => guide is not null
        && fast is { } fastest && slow is { } slowest
        && Math.Abs(fastest - guide.Fastest.SecondsPerKilometre) <= FrozenGuideRoundingSeconds
        && Math.Abs(slowest - guide.Slowest.SecondsPerKilometre) <= FrozenGuideRoundingSeconds;
}
