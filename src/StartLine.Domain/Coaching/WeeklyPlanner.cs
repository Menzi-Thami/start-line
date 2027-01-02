using System.Globalization;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Coaching;

/// <summary>
/// The rules-only weekly planner for a private plan. It reads the five assessments and designs next week as one
/// coordinated proposal: grow carefully when the evidence is there, hold when it isn't, ease when recovery says so.
/// It is also the fallback whenever an AI candidate is missing or invalid. Pure: no clock, no I/O.
/// </summary>
public static class WeeklyPlanner
{
    public const int ProgressWeeks = 2;
    public const int ExpiryDays = 6;
    public const int AssessmentDeadlineDays = 28;
    public const double QualifyingTrialKm = 10;
    public const double QualifyingLongRunKm = 24;
    public const double QualifyingWorkMinutes = 30;
    public const int RehearsalFromDays = 21;
    public const int RehearsalToDays = 34;

    public static ProposalLimits Limits(WeeklyEvidence evidence, WeeklyAssessment assessment)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(assessment);
        return new ProposalLimits(assessment.Endurance.RecentWeeklyKm, assessment.Endurance.LongestRecentKm,
            evidence.AsWritten || HoldsBack(evidence, assessment), evidence.Race.Date);
    }

    /// <summary>The runner's own evidence doesn't support more this week, whatever the plan has written around it.</summary>
    public static bool HoldsBack(WeeklyEvidence evidence, WeeklyAssessment assessment)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(assessment);
        return assessment.Recovery.Status is RecoveryState.Stop or RecoveryState.Strained or RecoveryState.Unknown
            || assessment.Endurance.Status is EnduranceStatus.Unknown or EnduranceStatus.Fading
            || PrivateWeekFocus.Phase(evidence, assessment) != PrivatePhase.Build
            || PrivateWeekFocus.Limiter(evidence, assessment) is TrainingLimiter.Threshold or TrainingLimiter.Speed or TrainingLimiter.Mixed
            || Eligible(evidence).Any(s => PrivateWeekFocus.Conflict(evidence, s))
            || TrainingBlock.JumpFactor(evidence) is not null;
    }

    /// <summary>Next week's proposal, or null when the plan as written is the recommendation.</summary>
    public static WeeklyProposal? Propose(WeeklyEvidence evidence, WeeklyAssessment assessment, string planStamp, PersonalWeekReview? latest)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(assessment);
        var limits = Limits(evidence, assessment);
        var week = Eligible(evidence).ToList();
        var rationale = new List<string>();
        var edits = new List<SessionEdit>();
        LongRunFormat? format = null;
        // The leg day gives way before the run does. What it can't settle, such as hard legs already done, still eases the run.
        var gym = GymAdaptation.Suggest(evidence, assessment);
        var settled = evidence with { Plan = GymAdaptation.Applied(evidence.Plan, gym) };
        var conflict = week.FirstOrDefault(s => PrivateWeekFocus.Conflict(settled, s));
        var consolidation = Consolidates(evidence, assessment);
        var repeat = week.Select(s => RepeatProgression.Suggest(evidence, assessment, s)).FirstOrDefault(edit => edit != null);

        if (assessment.Recovery.Status is RecoveryState.Stop or RecoveryState.Strained)
        {
            // Ease: the existing lighter-week and easy-instead rules, written as edits so they're accepted as one.
            rationale.AddRange(assessment.Recovery.Reasons.DefaultIfEmpty("Recovery markers are below your usual."));
            var strong = assessment.Recovery.Status == RecoveryState.Stop;
            var quality = week.FirstOrDefault(s => PrivatePrescription.IsHard(s) && !WeeklyAssessments.IsLong(s.Type));
            if (strong && quality is not null)
            {
                var easy = PrescriptionRevision.Apply(evidence.Plan, new CoachChange(CoachChangeKind.EasyInstead, evidence.ForWeek, SessionId: quality.Id), evidence.Today, evidence.ProtectedDates);
                edits.Add(new SessionEdit(quality.Id, quality, easy.Sessions.Single(s => s.Id == quality.Id), "Pain or fatigue: this quality session becomes easy."));
            }

            if (!strong && repeat is not null) edits.Add(repeat);
            var lighter = PrescriptionRevision.Apply(evidence.Plan, new CoachChange(CoachChangeKind.LighterWeek, evidence.ForWeek, PersonalCoach.LightestWeek), evidence.Today, evidence.ProtectedDates);
            foreach (var session in week.Where(s => edits.All(e => e.SessionId != s.Id)))
                if (lighter.Sessions.Single(s => s.Id == session.Id) is var shorter && !PrescriptionRevision.Same(session, shorter))
                    edits.Add(new SessionEdit(session.Id, session, shorter, "Easy and long running 15% shorter while you recover."));
        }
        else if (conflict is { IsTimeTrial: false, DistanceKm: >= 5 } && !WeeklyAssessments.IsLong(conflict.Type))
        {
            var easy = PrescriptionRevision.Apply(evidence.Plan, new CoachChange(CoachChangeKind.EasyInstead, evidence.ForWeek, SessionId: conflict.Id), evidence.Today, evidence.ProtectedDates);
            const string reason = "Keep this run easy within two days of a hard lower-body session.";
            edits.Add(new SessionEdit(conflict.Id, conflict, easy.Sessions.Single(s => s.Id == conflict.Id), reason));
            rationale.Add(reason);
        }
        else if (consolidation)
        {
            var reason = TrainingBlock.LighterWeekDue(evidence)
                ? "You've built for three weeks and no lighter week is written. Shorter easy and long runs now let it sink in."
                : "Distance rose across three completed weeks. Shorten easy and long runs for recovery.";
            var lighter = PrescriptionRevision.Apply(evidence.Plan, new CoachChange(CoachChangeKind.LighterWeek, evidence.ForWeek, PersonalCoach.LightestWeek), evidence.Today, evidence.ProtectedDates);
            foreach (var session in week)
                if (lighter.Sessions.Single(s => s.Id == session.Id) is var shorter && !PrescriptionRevision.Same(session, shorter))
                    edits.Add(new SessionEdit(session.Id, session, shorter, reason));
            rationale.Add(reason);
        }
        else if (TrainingBlock.JumpFactor(evidence) is { } keep)
        {
            var reason = string.Create(CultureInfo.InvariantCulture,
                $"Next week is written at {WeekKm(evidence.Plan, evidence.ForWeek):0} km and your biggest of the last four was {TrainingBlock.Recent(evidence)!.Max():0} km. Shorter easy and long runs make the step smaller.");
            var lighter = PrescriptionRevision.Apply(evidence.Plan, new CoachChange(CoachChangeKind.LighterWeek, evidence.ForWeek, keep), evidence.Today, evidence.ProtectedDates);
            foreach (var session in week)
                if (lighter.Sessions.Single(s => s.Id == session.Id) is var shorter && !PrescriptionRevision.Same(session, shorter))
                    edits.Add(new SessionEdit(session.Id, session, shorter, reason));
            rationale.Add(reason);
        }
        else if (repeat is not null)
        {
            edits.Add(repeat);
            rationale.Add(repeat.Reason);
        }
        else if (LimiterWorkouts.Suggest(evidence, assessment, week) is { } targeted)
        {
            edits.Add(targeted);
            rationale.Add(targeted.Reason);
        }
        else if (Benchmark(evidence, assessment, limits, week) is { } benchmark)
        {
            // A missing qualifying session comes first: it replaces an existing session, so the week doesn't grow.
            edits.Add(benchmark);
            rationale.Add(benchmark.Reason);
            rationale.Add(assessment.Speed.Summary);
            if (benchmark.After.Type == SessionType.LongRunRacePace) format = LongRunFormat.MarathonPaceBlocks;
        }
        else if (!limits.NoIncrease && latest is { Verdict: PersonalVerdict.Progress } && latest.TargetWeek == evidence.ForWeek
            && HasProgressionHistory(evidence))
        {
            var recent = limits.RecentWeeklyKm!.Value;
            var weekKm = WeekKm(evidence.Plan, evidence.ForWeek);
            var budget = Math.Round(Math.Max(0, (recent * WeeklyProposalRules.WeeklyGrowth) - weekKm), 2);
            var longRun = week.FirstOrDefault(s => s.Type == SessionType.LongRun && s.Steps is [{ Kind: StepKind.Run, Zone: PaceZone.LongRun or PaceZone.Easy }]);
            var lastWasQuality = LastLongRunWasQuality(evidence);
            if (longRun is not null)
            {
                var step = WeeklyOperations.LongRunStepKm;
                var ceiling = Math.Min(WeeklyOperations.MaxLongRunKm, (limits.LongestRecentKm ?? 0) + WeeklyOperations.LongRunStepKm);
                var target = Math.Floor(Math.Min(longRun.DistanceKm + Math.Min(step, budget), ceiling));
                if (target > longRun.DistanceKm + 0.4)
                {
                    edits.Add(new SessionEdit(longRun.Id, longRun, WeeklyOperations.WithDistance(longRun, target),
                        string.Create(CultureInfo.InvariantCulture, $"Two steady weeks: long run from {longRun.DistanceKm:0.#} to {target:0.#} km, all easy.")));
                    budget -= target - longRun.DistanceKm;
                    format = LongRunFormat.Easy;
                }
                else if (Choose(evidence, assessment, longRun, lastWasQuality) is { } chosen and not LongRunFormat.Easy)
                {
                    // Distance held: progress one variable, the long run's structure, at the same total.
                    var shaped = WeeklyOperations.AsLongRun(longRun, chosen, evidence.Plan.Paces);
                    edits.Add(new SessionEdit(longRun.Id, longRun, shaped, $"Same distance, new structure: {shaped.Title.ToLowerInvariant()}."));
                    format = chosen;
                    budget = 0;
                }
            }

            var easyRun = week.FirstOrDefault(s => s.Type == SessionType.Easy && s.DistanceKm is >= 5 and <= 12 && edits.All(e => e.SessionId != s.Id)
                && s.Steps is [{ Kind: StepKind.Run, Zone: PaceZone.Easy }]);
            if (easyRun is not null && budget >= 1 && format is null or LongRunFormat.Easy)
                edits.Add(new SessionEdit(easyRun.Id, easyRun, WeeklyOperations.WithDistance(easyRun, easyRun.DistanceKm + 1), "One extra easy kilometre."));

            if (edits.Count > 0)
            {
                rationale.Add(assessment.Endurance.Summary);
                rationale.Add(assessment.Speed.Summary);
            }
        }

        edits.AddRange(gym);
        rationale.AddRange(gym.Select(e => e.Reason));

        var uncertainty = assessment.Coverage.ToList();
        if (!consolidation && conflict is null && edits.Count == 0 && limits.NoIncrease && assessment.Recovery.Status is not (RecoveryState.Stop or RecoveryState.Strained))
            uncertainty.Add(evidence.Race.Date.DayNumber - evidence.ForWeek.DayNumber < WeeklyProposalRules.TaperDays
                ? "Taper: the plan stays as written and missed runs aren't made up."
                : "Not enough evidence to increase training this week.");
        if (edits.Count == 0) return null;

        var after = evidence.Plan with { Sessions = [.. evidence.Plan.Sessions.Select(s => edits.SingleOrDefault(e => e.SessionId == s.Id)?.After ?? s)] };
        // The outlook is read on the plan as it would be: a benchmark this proposal schedules is no longer a gap.
        var goal = Goal(evidence with { Plan = after }, assessment);
        return new WeeklyProposal(WeeklyProposal.CurrentVersion, evidence.ForWeek, planStamp, EvidenceStamp(evidence), ProposalSource.Rules,
            evidence.ForWeek.AddDays(ExpiryDays), rationale.Distinct().ToList(), uncertainty, goal, edits,
            WeekKm(evidence.Plan, evidence.ForWeek), WeekKm(after, evidence.ForWeek))
        {
            LongRun = format,
        };
    }

    /// <summary>A week that gets lighter because the build has earned it, not because anything is wrong.</summary>
    internal static bool Consolidates(WeeklyEvidence evidence, WeeklyAssessment assessment) =>
        !evidence.AsWritten && PrivateWeekFocus.Phase(evidence, assessment) == PrivatePhase.Recovery
        && assessment.Recovery.Status == RecoveryState.Good && WeekKm(evidence.Plan, evidence.ForWeek) >= assessment.Endurance.RecentWeeklyKm;

    /// <summary>
    /// A week the advisor designed, with the leg days the rules eased or moved still in it. The advisor never sees gym, so
    /// it can't decide against it.
    /// </summary>
    public static WeeklyProposal WithGymOf(WeeklyProposal proposal, WeeklyProposal? rules)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        var gym = GymEdits(rules);
        return gym.Count == 0 ? proposal : proposal with { Edits = [.. proposal.Edits, .. gym], Rationale = [.. proposal.Rationale, .. gym.Select(e => e.Reason)] };
    }

    /// <summary>The same recommendation with only its gym changes, every run as written. Null when it has none.</summary>
    public static WeeklyProposal? OnlyGym(WeeklyProposal? rules, WeeklyEvidence evidence, WeeklyAssessment assessment) =>
        GymEdits(rules) is not { Count: > 0 } gym ? null : rules! with
        {
            Edits = gym,
            Rationale = [.. gym.Select(e => e.Reason)],
            WeekKmAfter = rules.WeekKmBefore,
            Goal = Goal(evidence, assessment),
            LongRun = null,
        };

    private static List<SessionEdit> GymEdits(WeeklyProposal? proposal) => proposal?.Edits.Where(e => e.Before.Type == SessionType.Strength).ToList() ?? [];

    /// <summary>Old wins, a missing review or two copies of one week cannot establish consecutive readiness.</summary>
    private static bool HasProgressionHistory(WeeklyEvidence evidence) =>
        Enumerable.Range(1, ProgressWeeks).All(weeksAgo =>
        {
            var reviews = evidence.Reviews.Where(r => r.WeekStart == evidence.ForWeek.AddDays(-7 * weeksAgo)).ToList();
            return reviews.Count == 1 && reviews[0].Verdict == PersonalVerdict.Progress;
        });

    /// <summary>
    /// Which long-run format the evidence supports, from the matrix in the handover. Never two quality long runs on
    /// consecutive weekends, and a dress rehearsal only about three weeks before the race.
    /// </summary>
    public static LongRunFormat Choose(WeeklyEvidence evidence, WeeklyAssessment assessment, PrivateSession longRun, bool lastWasQuality)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(assessment);
        ArgumentNullException.ThrowIfNull(longRun);
        var days = evidence.Race.Date.DayNumber - longRun.Date.DayNumber;
        if (lastWasQuality || assessment.Recovery.Status != RecoveryState.Good || assessment.Endurance.Status is EnduranceStatus.Unknown or EnduranceStatus.Fading
            || assessment.Speed.Status is SpeedStatus.Unknown or SpeedStatus.Struggling)
            return LongRunFormat.Easy;
        if (days is >= RehearsalFromDays and <= RehearsalToDays && longRun.DistanceKm >= 24)
            return LongRunFormat.DressRehearsal;
        if (assessment.Endurance.Status == EnduranceStatus.Durable && assessment.Speed.Status == SpeedStatus.Improving)
            return longRun.DistanceKm >= 20 ? LongRunFormat.MarathonPaceBlocks
                : longRun.DistanceKm >= 18 ? LongRunFormat.FastFinish
                : longRun.DistanceKm >= 16 ? LongRunFormat.Progression : LongRunFormat.Easy;
        if (assessment.Endurance.Status == EnduranceStatus.Durable && longRun.DistanceKm >= 18) return LongRunFormat.FastFinish;
        return longRun.DistanceKm >= 16 ? LongRunFormat.Progression : LongRunFormat.Easy;
    }

    /// <summary>
    /// The goal, the estimate and what's missing to judge it, kept apart. A faster short benchmark justifies a controlled
    /// test, never a marathon goal on its own; a goal upgrade needs a 10 km trial and a 24 km marathon-pace long run.
    /// </summary>
    public static GoalRead Goal(WeeklyEvidence evidence, WeeklyAssessment assessment)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(assessment);
        var race = evidence.Race;
        var deadline = race.Date.AddDays(-AssessmentDeadlineDays);
        var gaps = new List<string>();
        var benchmark = assessment.Speed.Benchmark;
        var dates = evidence.Reviews.Where(r => r.TimeTrial is not null).Select(r => r.WeekStart).Take(3).ToList();
        int? fast = null, slow = null, testPace = null;
        if (benchmark is { PredictedRaceSeconds: { } predicted, RaceKm: { } km } && Math.Abs(km - race.DistanceKm) < 0.3)
        {
            // A shorter benchmark predicts less surely: widen the range for anything under 10 km.
            var spread = benchmark.Metres >= QualifyingTrialKm * 1000 ? 0.03 : 0.06;
            fast = (int)Math.Round(predicted * (1 - spread));
            slow = (int)Math.Round(predicted * (1 + spread));
            if (predicted < evidence.GoalSeconds && assessment.Endurance.Status != EnduranceStatus.Fading)
                testPace = (int)Math.Floor(predicted / race.DistanceKm);
            if (assessment.Endurance.Status == EnduranceStatus.Fading)
                gaps.Add("Your benchmark is faster, but late-run pace and heart-rate drift say endurance isn't there yet: the goal holds.");
        }

        if (Math.Abs(race.DistanceKm - 42.195) < 0.1)
        {
            var (trial, longRun) = Qualifying(evidence, deadline);
            if (!trial) gaps.Add(string.Create(CultureInfo.InvariantCulture, $"No {QualifyingTrialKm:0} km time trial is scheduled before {deadline:d MMM}, so a faster goal can't be confirmed."));
            if (!longRun) gaps.Add(string.Create(CultureInfo.InvariantCulture, $"No {QualifyingLongRunKm:0} km long run with {QualifyingWorkMinutes:0} minutes at marathon pace is scheduled before {deadline:d MMM}."));
            if ((!trial || !longRun) && deadline.DayNumber - evidence.Today.DayNumber >= 14 && assessment.Recovery.Status == RecoveryState.Good)
                gaps.Add("There is still time to add the missing session; it would replace an existing one, not add to the week.");
            else if (!trial || !longRun)
                gaps.Add("The outlook stays uncertain: there isn't time or recovery to add a qualifying session safely.");
        }

        var confidence = fast is null ? "low" : gaps.Count == 0 && benchmark!.Metres >= QualifyingTrialKm * 1000 ? "high" : "medium";
        return new GoalRead(evidence.GoalSeconds, fast, slow, confidence, dates, testPace, gaps);
    }

    public static double WeekKm(PrivatePrescription plan, DateOnly monday)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return Math.Round(plan.Sessions.Where(s => s.Date >= monday && s.Date < monday.AddDays(7)).Sum(s => s.DistanceKm), 2);
    }

    /// <summary>A stamp of the evidence a proposal was made from: new runs, check-ins or recovery change it.</summary>
    public static string EvidenceStamp(WeeklyEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        var text = string.Join('|', evidence.Runs.OrderBy(r => r.Date).Select(r => string.Create(CultureInfo.InvariantCulture, $"{r.Date:yyyyMMdd}:{r.Kilometres:0.00}")))
            + "#" + string.Join('|', evidence.Feedback.OrderBy(f => f.Date).Select(f => string.Create(CultureInfo.InvariantCulture, $"{f.Date:yyyyMMdd}:{f.Effort}:{f.Pain}")))
            + "#" + evidence.Recovery.Count.ToString(CultureInfo.InvariantCulture);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..16];
    }

    /// <summary>
    /// Whether the two sessions a faster marathon goal needs are covered before the assessment deadline: a 10 km time
    /// trial and a 24 km long run with 30 minutes at marathon pace. Each is covered when it's still scheduled, or was
    /// done in one of the last two reviews.
    /// </summary>
    public static (bool Trial, bool LongRun) Qualifying(WeeklyEvidence evidence, DateOnly deadline)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        var remaining = evidence.Plan.Sessions.Where(s => s.Date >= evidence.Today && s.Date <= deadline).ToList();
        var recent = evidence.Reviews.OrderByDescending(r => r.WeekStart).Take(2).ToList();
        var trial = remaining.Any(s => s.IsTimeTrial && s.Steps.Any(x => x.Zone == PaceZone.Race && x.DistanceKm >= QualifyingTrialKm))
            || recent.Any(r => r.TimeTrial is { Metres: >= (int)(QualifyingTrialKm * 1000) });
        var longRun = remaining.Any(s => s.Type == SessionType.LongRunRacePace && s.DistanceKm >= QualifyingLongRunKm && WeeklyOperations.WorkMinutes(s) >= QualifyingWorkMinutes)
            || recent.SelectMany(r => r.Sessions).Any(o => o.DoneKm >= QualifyingLongRunKm && o.WorkMinutesPlanned >= QualifyingWorkMinutes
                && o.WorkMinutesAtPace >= 0.9 * o.WorkMinutesPlanned);
        return (trial, longRun);
    }

    /// <summary>
    /// Schedules a missing qualifying session in place of one already in next week: a quality run of 12 km or more becomes
    /// the 10 km time trial, or a long run of 24 km or more gets marathon-pace blocks. Only for a marathon, before the
    /// assessment deadline, when recovery is good and nothing argues against more intensity. The runner still accepts it.
    /// </summary>
    public static SessionEdit? Benchmark(WeeklyEvidence evidence, WeeklyAssessment assessment, ProposalLimits limits, IReadOnlyList<PrivateSession> week)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(assessment);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(week);
        var deadline = evidence.Race.Date.AddDays(-AssessmentDeadlineDays);
        if (limits.NoIncrease || assessment.Recovery.Status != RecoveryState.Good || Math.Abs(evidence.Race.DistanceKm - 42.195) > 0.1 || evidence.ForWeek > deadline)
            return null;
        var (trial, longRun) = Qualifying(evidence, deadline);
        if (!trial && assessment.Speed.Status is not SpeedStatus.Struggling
            && week.FirstOrDefault(s => s.Date <= deadline && !PrivateWeekFocus.NearLegDay(evidence, evidence.Gym.DayOf(s)) && WeeklyOperations.CanHostTimeTrial(s)) is { } host)
            return new SessionEdit(host.Id, host, WeeklyOperations.AsTimeTrial(host, evidence.Plan.Paces),
                string.Create(CultureInfo.InvariantCulture, $"Scheduled a 10 km time trial in place of {host.Title}: a faster goal needs one before {deadline:d MMM}."));
        if (!longRun && assessment.Endurance.Status is EnduranceStatus.Building or EnduranceStatus.Durable && !LastLongRunWasQuality(evidence)
            && week.FirstOrDefault(s => s.Date <= deadline && s.Type == SessionType.LongRun && s.DistanceKm >= QualifyingLongRunKm) is { } run
            && WeeklyOperations.AsLongRun(run, LongRunFormat.MarathonPaceBlocks, evidence.Plan.Paces) is var shaped
            && WeeklyOperations.WorkMinutes(shaped) >= QualifyingWorkMinutes)
            return new SessionEdit(run.Id, run, shaped,
                string.Create(CultureInfo.InvariantCulture, $"Marathon-pace blocks in this long run, same distance: a faster goal needs {QualifyingWorkMinutes:0} minutes at marathon pace on a long run before {deadline:d MMM}."));
        return null;
    }

    private static IEnumerable<PrivateSession> Eligible(WeeklyEvidence evidence) =>
        evidence.Plan.Sessions.Where(s => s.Date > evidence.Today && s.Date >= evidence.ForWeek && s.Date < evidence.ForWeek.AddDays(7)
            && s.Type != SessionType.Race && !evidence.ProtectedDates.Contains(s.Date)).OrderBy(s => s.Date);

    private static bool LastLongRunWasQuality(WeeklyEvidence evidence)
    {
        var lastWeek = evidence.ForWeek.AddDays(-7);
        return evidence.Written.Any(s => s.Date >= lastWeek && s.Date < evidence.ForWeek
            && s.Type is SessionType.LongRunFastFinish or SessionType.LongRunRacePace);
    }
}
