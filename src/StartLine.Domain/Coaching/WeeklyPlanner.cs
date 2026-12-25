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
        var raceDate = evidence.Race.Date;
        var noIncrease = assessment.Recovery.Status is RecoveryState.Stop or RecoveryState.Strained or RecoveryState.Unknown
            || assessment.Endurance.Status is EnduranceStatus.Unknown or EnduranceStatus.Fading
            || raceDate.DayNumber - evidence.ForWeek.DayNumber < WeeklyProposalRules.TaperDays;
        return new ProposalLimits(assessment.Endurance.RecentWeeklyKm, assessment.Endurance.LongestRecentKm, noIncrease, raceDate);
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

            var lighter = PrescriptionRevision.Apply(evidence.Plan, new CoachChange(CoachChangeKind.LighterWeek, evidence.ForWeek, PersonalCoach.LightestWeek), evidence.Today, evidence.ProtectedDates);
            foreach (var session in week.Where(s => edits.All(e => e.SessionId != s.Id)))
                if (lighter.Sessions.Single(s => s.Id == session.Id) is var shorter && !PrescriptionRevision.Same(session, shorter))
                    edits.Add(new SessionEdit(session.Id, session, shorter, "Easy and long running 15% shorter while you recover."));
            foreach (var gym in week.Where(s => s.Type == SessionType.Strength && s.Gym == GymClass.Lower))
                edits.Add(new SessionEdit(gym.Id, gym, WeeklyOperations.ReduceLowerBody(gym), "Lighter legs work while you recover."));
        }
        else if (!limits.NoIncrease && latest is { Verdict: PersonalVerdict.Progress } && evidence.Reviews.Count(r => r.Verdict == PersonalVerdict.Progress) >= 2)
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
                var keyDates = edits.Where(e => e.After.Type != SessionType.Strength && (WeeklyAssessments.IsLong(e.After.Type) || PrivatePrescription.IsHard(e.After)))
                    .Select(e => e.After.Date).ToHashSet();
                foreach (var gym in week.Where(s => s.Type == SessionType.Strength && s.Gym == GymClass.Lower
                    && (keyDates.Contains(s.Date.AddDays(1)) || keyDates.Contains(s.Date)) && !s.ReducedLoad))
                    edits.Add(new SessionEdit(gym.Id, gym, WeeklyOperations.ReduceLowerBody(gym), "Lighter legs work the day before a bigger long run."));
                rationale.Add(assessment.Endurance.Summary);
                rationale.Add(assessment.Speed.Summary);
            }
        }

        var goal = Goal(evidence, assessment);
        var uncertainty = assessment.Coverage.ToList();
        if (limits.NoIncrease && assessment.Recovery.Status is not (RecoveryState.Stop or RecoveryState.Strained))
            uncertainty.Add(evidence.Race.Date.DayNumber - evidence.ForWeek.DayNumber < WeeklyProposalRules.TaperDays
                ? "Taper: the plan stays as written and missed runs aren't made up."
                : "Not enough evidence to increase training this week.");
        if (edits.Count == 0) return null;

        var after = evidence.Plan with { Sessions = [.. evidence.Plan.Sessions.Select(s => edits.SingleOrDefault(e => e.SessionId == s.Id)?.After ?? s)] };
        return new WeeklyProposal(WeeklyProposal.CurrentVersion, evidence.ForWeek, planStamp, EvidenceStamp(evidence), ProposalSource.Rules,
            evidence.ForWeek.AddDays(ExpiryDays), rationale.Distinct().ToList(), uncertainty, goal, edits,
            WeekKm(evidence.Plan, evidence.ForWeek), WeekKm(after, evidence.ForWeek))
        {
            LongRun = format,
            FuelGuidance = FuelGuidance(assessment, edits),
        };
    }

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
        if (days is >= RehearsalFromDays and <= RehearsalToDays && longRun.DistanceKm >= 24 && assessment.Fuel.LatestTolerated is not null)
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
            var remaining = evidence.Plan.Sessions.Where(s => s.Date >= evidence.Today && s.Date <= deadline).ToList();
            var trial = remaining.Any(s => s.Title.Contains("time trial", StringComparison.OrdinalIgnoreCase)
                && s.Steps.Any(x => x.Zone == PaceZone.Race && x.DistanceKm >= QualifyingTrialKm));
            var longRun = remaining.Any(s => s.Type == SessionType.LongRunRacePace && s.DistanceKm >= QualifyingLongRunKm && WeeklyOperations.WorkMinutes(s) >= QualifyingWorkMinutes);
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

    private static IEnumerable<PrivateSession> Eligible(WeeklyEvidence evidence) =>
        evidence.Plan.Sessions.Where(s => s.Date > evidence.Today && s.Date >= evidence.ForWeek && s.Date < evidence.ForWeek.AddDays(7)
            && s.Type != SessionType.Race && !evidence.ProtectedDates.Contains(s.Date)).OrderBy(s => s.Date);

    private static bool LastLongRunWasQuality(WeeklyEvidence evidence)
    {
        var lastWeek = evidence.ForWeek.AddDays(-7);
        return evidence.Plan.Sessions.Any(s => s.Date >= lastWeek && s.Date < evidence.ForWeek
            && s.Type is SessionType.LongRunFastFinish or SessionType.LongRunRacePace);
    }

    private static string? FuelGuidance(WeeklyAssessment assessment, List<SessionEdit> edits)
    {
        var longRun = edits.Select(e => e.After).FirstOrDefault(s => WeeklyAssessments.IsLong(s.Type));
        if (longRun is null || longRun.DistanceKm < 18) return null;
        return assessment.Fuel.LatestTolerated is { CarbsPerHour: { } carbs }
            ? string.Create(CultureInfo.InvariantCulture, $"Fuel the long run as you did on {assessment.Fuel.LatestTolerated.Date:d MMM}: about {carbs:0} g carbohydrate an hour, which you tolerated. Change one thing at a time.")
            : "Practise fuelling on the long run and log what you took, so race day uses only what you've tested.";
    }
}
