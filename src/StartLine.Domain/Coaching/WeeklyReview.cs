using StartLine.Domain.Plans;

namespace StartLine.Domain.Coaching;

public enum RecoveryReadiness { NotReported, Ready, Tired, Unwell }
public sealed record WeeklyReviewFacts(PlanWeek Target, PlanWeek Reviewed, RecoveryReadiness Recovery, TimeSpan GoalTime,
    bool AdditionalRuns = false, bool ReportedPain = false, ProgressFacts? Progress = null);

/// <summary>What the coach needs to know to choose the week's distance and long run. Without it, both stay as written.</summary>
/// <param name="MostKm">The biggest week the plan is meant to build to, for its race and level: distance never steps up past it.</param>
/// <param name="RanKm">What they ran last week, and the week before: null when any of it is unknown.</param>
/// <param name="RacePaceNext">The long run after this one has the plan's race-pace blocks, so this one stays easy.</param>
public sealed record ProgressFacts(DistanceCategory Category, DateOnly RaceDate, double MostKm, EnduranceStatus Durability, double? RanKm = null, double? RanKmBefore = null,
    Experience Experience = Experience.Regular, bool RacePaceNext = false);

/// <summary>The one part of training a strong runner's week steps up in. Never two at once.</summary>
public enum StepUp { None, Distance, LongRun, Workout }

/// <summary>Safeguards for newly reviewed calls. Neither historical generator nor old accepted decisions change.</summary>
public static class WeeklyReview
{
    public static CoachDecision Guide(CoachDecision candidate, IReadOnlyList<RunEvidence> evidence, IReadOnlyList<CoachDecision> previous, WeeklyReviewFacts facts)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(facts);
        var (target, reviewed, recovery, goal, additional, pain, info) = facts;
        var last = previous.LastOrDefault(c => c.WeekStart < candidate.WeekStart);
        var previousFactor = last?.FactorAgainst(goal) ?? 1;
        var priorTime = last?.Fitness is { } prior ? prior > goal ? prior : goal : TimeSpan.FromSeconds(goal.TotalSeconds * previousFactor);
        var heldFitness = candidate.Fitness is { } measured && measured < priorTime && priorTime > goal ? priorTime : candidate.Fitness;
        if (pain || evidence.Any(e => e.CheckIn?.Pain == PainLevel.ChangedRunning) || recovery == RecoveryReadiness.Unwell)
            return candidate with
            {
                Verdict = CoachVerdict.Hurting,
                HoldVolume = true,
                DoseStep = -1,
                CutbackNow = true,
                Fitness = heldFitness,
                PaceFactor = Math.Max(candidate.PaceFactor, previousFactor),
                Reasons = [recovery == RecoveryReadiness.Unwell ? CoachReason.RecoveryIllness : CoachReason.Pain]
            };
        if (recovery == RecoveryReadiness.Tired)
            return candidate with
            {
                Verdict = CoachVerdict.Struggling,
                HoldVolume = true,
                DoseStep = -1,
                Fitness = heldFitness,
                PaceFactor = Math.Max(candidate.PaceFactor, previousFactor),
                LongRun = LongRunFor(info, target, easing: true, last),
                WeeklyKm = info is null || candidate.CutbackNow ? null : WeeklyMileage.Eased(target, reviewed),
                Reasons = [.. candidate.Reasons, CoachReason.RecoveryFatigue]
            };
        var consecutive = StrongWeeks.Enough([.. previous.Where(c => c.WeekStart < candidate.WeekStart), candidate]);
        var complete = !additional && evidence.Count > 0 && evidence.All(e => e.IsKnown && e.CompletedAsPlanned
            && (e.CheckIn?.DistanceUnreported != true || e.RecordedKm is not null) && e.CheckIn?.Pain is not (PainLevel.Niggle or PainLevel.ChangedRunning));
        var recoveryWeek = target.IsCutback || target.Phase is TrainingPhase.Taper or TrainingPhase.RaceWeek;
        var progress = candidate.Verdict == CoachVerdict.Thriving && consecutive && complete && recovery == RecoveryReadiness.Ready && !recoveryWeek;
        var volumeGrows = target.PlannedKm > reviewed.PlannedKm + 0.1;
        var easing = candidate.HoldVolume || candidate.CutbackNow || candidate.DoseStep < 0;
        var (step, km) = progress ? Choose(info, target, reviewed, evidence, candidate, previous, volumeGrows) : (StepUp.None, null);
        if (easing && info is not null && candidate.Reasons.Contains(CoachReason.MissedVolume)
            && last?.WeekStart == candidate.WeekStart.AddDays(-7) && last.Reasons.Contains(CoachReason.MissedVolume))
        {
            // Two short weeks running: the plan has drifted from the runner, so it restarts from where they are.
            km = WeeklyMileage.Down(info.RanKm, info.RanKmBefore, reviewed.PlannedKm);
        }
        else if (info is not null && candidate is { Verdict: CoachVerdict.Struggling, CutbackNow: false } && !candidate.Reasons.Contains(CoachReason.MissedVolume))
        {
            // The running itself was too much, so the next week asks for less. A week cut short by life only holds.
            km = WeeklyMileage.Eased(target, reviewed);
        }

        var dose = step == StepUp.Workout ? Math.Max(1, candidate.DoseStep) : Math.Min(0, candidate.DoseStep);
        var demand = volumeGrows || step != StepUp.None;
        var factor = progress && !demand ? candidate.PaceFactor : Math.Max(candidate.PaceFactor, previousFactor);
        var longRun = step == StepUp.LongRun ? LongRunFormat.Progression
            : recoveryWeek || candidate.Verdict == CoachVerdict.NotEnoughToGoOn ? null
            : LongRunFor(info, target, easing, last);
        // Goal-pace blocks ask more than the finish the plan wrote, so they wait for a week that isn't already growing.
        if (demand && longRun == LongRunFormat.MarathonPaceBlocks && LongRunOf(target)?.Type == SessionType.LongRunFastFinish) longRun = null;

        var reasons = candidate.Reasons.ToList();
        if (candidate.Verdict == CoachVerdict.Thriving && !progress) reasons.Add(recoveryWeek ? CoachReason.RecoveryWeek : CoachReason.BuildingConsistency);
        else if (progress && demand) reasons.Add(CoachReason.OneDemandAtATime);
        if (progress && info is not null && candidate.Fitness is null && info.Category is not (DistanceCategory.Ultra or DistanceCategory.LongUltra)) reasons.Add(CoachReason.TimeTrialNext);
        if (candidate.Verdict == CoachVerdict.OnTrack && complete && reviewed.IsCutback)
        {
            reasons.Remove(CoachReason.RanAsPlanned);
            reasons.Add(CoachReason.LighterWeekDone);
        }

        // A fast session in an incomplete week cannot bank a strong week towards a future goal upgrade.
        var verdict = candidate.Verdict == CoachVerdict.Thriving && !complete ? CoachVerdict.OnTrack : candidate.Verdict;
        return candidate with { Verdict = verdict, DoseStep = dose, PaceFactor = factor, Fitness = !progress || demand ? heldFitness : candidate.Fitness, WeeklyKm = km, LongRun = longRun, Reasons = reasons };
    }

    /// <summary>
    /// The one step up a strong week earns. Longer races grow the distance first, then the long run, then the hard session;
    /// a 5K or 10K starts with the hard session, which is what it's raced on. Whatever stepped up last week waits its turn.
    /// </summary>
    private static (StepUp Step, double? Km) Choose(
        ProgressFacts? info, PlanWeek target, PlanWeek reviewed, IReadOnlyList<RunEvidence> evidence, CoachDecision candidate, IReadOnlyList<CoachDecision> previous, bool volumeGrows)
    {
        if (info is null) return (!volumeGrows && candidate.DoseStep > 0 ? StepUp.Workout : StepUp.None, null);
        var km = WeeklyMileage.Up(target.PlannedKm, reviewed.PlannedKm, info.MostKm,
            WeeklyMileage.StepFor(StrongWeeks.InARow([.. previous.Where(c => c.WeekStart < candidate.WeekStart), candidate]), info.Durability, info.Experience, info.Category));
        var lastWasQuality = evidence.Any(e => WeeklyAssessments.IsLong(e.ActualType) && e.ActualType != SessionType.LongRun);
        var possible = new List<StepUp>(3);
        if (km is not null) possible.Add(StepUp.Distance);
        if (!volumeGrows && !info.RacePaceNext && LongRunChoice.MayStepUp(LongRunOf(target), info.Durability, lastWasQuality)) possible.Add(StepUp.LongRun);
        if (!volumeGrows) possible.Insert(Durability.Matters(info.Category) ? possible.Count : 0, StepUp.Workout);

        var last = previous.LastOrDefault(c => c.WeekStart < candidate.WeekStart && !StrongWeeks.IsLighterWeek(c));
        var before = last is null || last.HoldVolume ? StepUp.None
            : last.WeeklyKm is not null ? StepUp.Distance : last.DoseStep > 0 ? StepUp.Workout
            : last.LongRun == LongRunFormat.Progression ? StepUp.LongRun : StepUp.None;
        var chosen = possible.Where(s => s != before).Concat(possible).FirstOrDefault();
        return (chosen, chosen == StepUp.Distance ? km : null);
    }

    private static LongRunFormat? LongRunFor(ProgressFacts? info, PlanWeek target, bool easing, CoachDecision? last) =>
        info is not null && LongRunOf(target) is { } written
            ? LongRunChoice.For(written, info.Category, info.RaceDate.DayNumber - written.Date.DayNumber, info.Durability, easing, last?.LongRun)
            : null;

    private static PlannedSession? LongRunOf(PlanWeek week) => week.Sessions.FirstOrDefault(s => WeeklyAssessments.IsLong(s.Type));
}
