using System.Globalization;
using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;

namespace StartLine.Application.Features.PersonalCoach;

public enum WeeklyPlanOperation { SetDistance, LongRunFormat, ScheduleTimeTrial, SetIntervalFormat, SetThresholdWorkout, AdjustTrainingPaces, AdjustRecoveryDuration }

/// <summary>A session the provider may change, under a reference that only means something inside one request.</summary>
public sealed record WeeklyPlanSlot(string Ref, string Day, string Type, double Km, double WorkMinutes, IReadOnlyList<string> Operations, IReadOnlyList<string>? SpeedOptions = null);

/// <summary>
/// Everything a provider sees: numbers and categories only. No names, email, stable ids, routes, raw traces, free text,
/// credentials, or anything synced from Strava (the evidence comes from the runner's own watch).
/// </summary>
public sealed record WeeklyPlanRequest(int DaysToRace, double WeekKm, double? RecentWeeklyKm, double? LongestRecentKm, double? MaxWeekKm,
    bool NoIncrease, string Speed, string Endurance, double? Decoupling, string Recovery, int RecoveryObservations,
    bool TrialNeeded, bool QualifyingLongRunNeeded, int DaysToQualifyingDeadline, IReadOnlyList<WeeklyPlanSlot> Slots);

public sealed record WeeklyPlanCandidateEdit(string Ref, WeeklyPlanOperation Operation, double? Km, LongRunFormat? Format, SpeedWorkout? Speed = null);

public sealed record WeeklyPlanCandidate(bool Change, IReadOnlyList<WeeklyPlanCandidateEdit> Edits);

/// <param name="Outcome">A reason code only: ok, not_configured, timeout, rate_limited, unavailable, refused, malformed.</param>
public sealed record WeeklyPlanAdvice(WeeklyPlanCandidate? Candidate, string Outcome);

/// <summary>An optional provider that designs a whole week inside the allowed operations. It never writes anything.</summary>
public interface IWeeklyPlanAdvisor
{
    Task<WeeklyPlanAdvice> ProposeAsync(WeeklyPlanRequest request, CancellationToken cancellationToken);
}

/// <summary>Turns evidence into a provider request, and a provider's answer back into a proposal for the domain to check.</summary>
public static class WeeklyPlanEngine
{
    private static WeeklyPlanOperation OperationFor(SpeedWorkout workout) => workout switch
    {
        SpeedWorkout.Threshold => WeeklyPlanOperation.SetThresholdWorkout,
        SpeedWorkout.Faster or SpeedWorkout.Slower => WeeklyPlanOperation.AdjustTrainingPaces,
        SpeedWorkout.LongerRecovery => WeeklyPlanOperation.AdjustRecoveryDuration,
        _ => WeeklyPlanOperation.SetIntervalFormat,
    };

    public static WeeklyPlanRequest Request(WeeklyEvidence evidence, WeeklyAssessment assessment, ProposalLimits limits, out IReadOnlyDictionary<string, PrivateSession> refs)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(assessment);
        ArgumentNullException.ThrowIfNull(limits);
        var map = new Dictionary<string, PrivateSession>();
        var slots = new List<WeeklyPlanSlot>();
        foreach (var session in evidence.Plan.Sessions.Where(s => s.Date > evidence.Today && s.Date >= evidence.ForWeek && s.Date < evidence.ForWeek.AddDays(7)
            && s.Type is not (SessionType.Race or SessionType.Strength) && !evidence.ProtectedDates.Contains(s.Date)).OrderBy(s => s.Date))
        {
            var operations = new List<string>();
            if (session.Steps.Any(s => s.Zone is Domain.Running.PaceZone.Easy or Domain.Running.PaceZone.LongRun && s.DistanceKm is not null)) operations.Add(nameof(WeeklyPlanOperation.SetDistance));
            if (WeeklyAssessments.IsLong(session.Type)) operations.Add(nameof(WeeklyPlanOperation.LongRunFormat));
            if (WeeklyOperations.CanHostTimeTrial(session)) operations.Add(nameof(WeeklyPlanOperation.ScheduleTimeTrial));
            var options = new List<string>();
            if (WeeklySpeed.Eligible(session) && !limits.NoIncrease && limits.RecentWeeklyKm is not null
                && assessment.Recovery.Status == RecoveryState.Good && assessment.Speed.Status != SpeedStatus.Unknown
                && limits.RaceDate.DayNumber - session.Date.DayNumber >= WeeklyProposalRules.TaperDays
                && !evidence.Plan.Sessions.Any(s => s.Id != session.Id && s.Date >= evidence.ForWeek && s.Date < evidence.ForWeek.AddDays(7)
                    && (s.IsTimeTrial || WeeklyAssessments.IsLong(s.Type) && WeeklyOperations.WorkMinutes(s) > 0)))
            {
                foreach (var workout in Enum.GetValues<SpeedWorkout>())
                {
                    if (assessment.Speed.Status == SpeedStatus.Struggling && workout is not (SpeedWorkout.Slower or SpeedWorkout.LongerRecovery)) continue;
                    if (workout == SpeedWorkout.Faster && assessment.Speed.Status != SpeedStatus.Improving) continue;
                    try
                    {
                        var replacement = WeeklySpeed.Build(session, evidence.Plan.Paces, workout);
                        if (replacement.DistanceKm != session.DistanceKm) continue;
                    }
                    catch (DomainException)
                    {
                        continue;
                    }
                    options.Add(workout.ToString());
                    var operation = OperationFor(workout).ToString();
                    if (!operations.Contains(operation)) operations.Add(operation);
                }
            }
            if (operations.Count == 0) continue;
            var key = string.Create(CultureInfo.InvariantCulture, $"s{map.Count + 1}");
            map[key] = session;
            slots.Add(new WeeklyPlanSlot(key, session.Date.DayOfWeek.ToString(), session.Type.ToString(), session.DistanceKm,
                Math.Round(WeeklyOperations.WorkMinutes(session), 1), operations, options));
        }

        refs = map;
        var deadline = limits.RaceDate.AddDays(-WeeklyPlanner.AssessmentDeadlineDays);
        var marathon = Math.Abs(evidence.Race.DistanceKm - 42.195) < 0.1 && evidence.ForWeek <= deadline;
        var (trial, longRun) = WeeklyPlanner.Qualifying(evidence, deadline);
        double? maxWeek = limits.RecentWeeklyKm is { } recent && !limits.NoIncrease ? Math.Round(recent * WeeklyProposalRules.WeeklyGrowth, 1) : null;
        return new WeeklyPlanRequest(limits.RaceDate.DayNumber - evidence.ForWeek.DayNumber, WeeklyPlanner.WeekKm(evidence.Plan, evidence.ForWeek),
            limits.RecentWeeklyKm, limits.LongestRecentKm, maxWeek, limits.NoIncrease, assessment.Speed.Status.ToString(), assessment.Endurance.Status.ToString(),
            assessment.Endurance.Decoupling, assessment.Recovery.Status.ToString(), assessment.Recovery.Observations,
            marathon && !trial, marathon && !longRun, deadline.DayNumber - evidence.ForWeek.DayNumber, slots);
    }

    /// <summary>
    /// The provider's edits, written by the same operations the rules use. Unknown references, repeated sessions or
    /// operations a slot doesn't allow reject the whole candidate. The provider's own words are never shown.
    /// </summary>
    public static WeeklyProposal FromCandidate(WeeklyPlanCandidate candidate, IReadOnlyDictionary<string, PrivateSession> refs, WeeklyEvidence evidence,
        WeeklyAssessment assessment, string planStamp)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(refs);
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(assessment);
        if (!candidate.Change || candidate.Edits.Count is 0 or > 7 || candidate.Edits.Select(e => e.Ref).Distinct().Count() != candidate.Edits.Count)
            throw new DomainException("unusable_candidate");
        var slots = Request(evidence, assessment, WeeklyPlanner.Limits(evidence, assessment), out _).Slots;
        var edits = new List<SessionEdit>();
        LongRunFormat? format = null;
        foreach (var edit in candidate.Edits)
        {
            if (!refs.TryGetValue(edit.Ref, out var session)) throw new DomainException("unknown_reference");
            if (!slots.Any(s => s.Ref == edit.Ref && s.Operations.Contains(edit.Operation.ToString()))) throw new DomainException("unsupported_operation");
            if (edit.Speed is { } speed && (candidate.Edits.Count != 1 || edit.Km != null || edit.Format != null
                || OperationFor(speed) != edit.Operation || !slots.Any(s => s.Ref == edit.Ref && s.SpeedOptions?.Contains(speed.ToString()) == true)))
                throw new DomainException("invalid_speed_selection");
            var after = edit switch
            {
                { Speed: { } workout } => WeeklySpeed.Build(session, evidence.Plan.Paces, workout),
                { Operation: WeeklyPlanOperation.SetDistance, Km: { } km } when double.IsFinite(km) && km is > 0 and <= WeeklyOperations.MaxLongRunKm
                    => WeeklyOperations.WithDistance(session, Math.Round(km, 1)),
                { Operation: WeeklyPlanOperation.LongRunFormat, Format: { } f } when Enum.IsDefined(f) => WeeklyOperations.AsLongRun(session, f, evidence.Plan.Paces),
                { Operation: WeeklyPlanOperation.ScheduleTimeTrial } => WeeklyOperations.AsTimeTrial(session, evidence.Plan.Paces),
                _ => throw new DomainException("invalid_operation"),
            };
            if (edit.Operation == WeeklyPlanOperation.LongRunFormat) format = edit.Format;
            edits.Add(new SessionEdit(session.Id, session, after, Reason(session, after)));
        }

        var revised = evidence.Plan with { Sessions = [.. evidence.Plan.Sessions.Select(s => edits.SingleOrDefault(e => e.SessionId == s.Id)?.After ?? s)] };
        return new WeeklyProposal(WeeklyProposal.CurrentVersion, evidence.ForWeek, planStamp, WeeklyPlanner.EvidenceStamp(evidence), ProposalSource.Provider,
            evidence.ForWeek.AddDays(WeeklyPlanner.ExpiryDays), [assessment.Endurance.Summary, assessment.Speed.Summary, .. assessment.Recovery.Reasons],
            assessment.Coverage, WeeklyPlanner.Goal(evidence with { Plan = revised }, assessment), edits, WeeklyPlanner.WeekKm(evidence.Plan, evidence.ForWeek), WeeklyPlanner.WeekKm(revised, evidence.ForWeek))
        {
            LongRun = format,
        };
    }

    /// <summary>A short line for the card: the week's total and how many sessions change.</summary>
    public static string Summary(WeeklyProposal proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        var gym = proposal.Edits.Where(e => e.Before.Type == SessionType.Strength).ToList();
        var runs = proposal.Edits.Count - gym.Count;
        var moved = gym.Count(e => e.After.Date != e.Before.Date);
        static string Count(int n, string what, string how) => n == 1 ? $"1 {what} {how}" : $"{n} {what}s {how}";
        string[] changes = [.. new[] { (N: runs, Text: Count(runs, "run", "adjusted")), (N: moved, Text: Count(moved, "gym session", "moved")),
            (N: gym.Count - moved, Text: Count(gym.Count - moved, "gym session", "lighter")) }.Where(c => c.N > 0).Select(c => c.Text)];
        var distance = runs == 0 ? string.Create(CultureInfo.InvariantCulture, $"{proposal.WeekKmBefore:0.#} km as planned")
            : string.Create(CultureInfo.InvariantCulture, $"{proposal.WeekKmBefore:0.#} km to {proposal.WeekKmAfter:0.#} km");
        var trial = proposal.Edits.Any(e => e.After.IsTimeTrial && !e.Before.IsTimeTrial) ? ", including a 10 km time trial" : "";
        return string.Create(CultureInfo.InvariantCulture,
            $"Week of {proposal.ForWeek:d MMM}: {distance}, {string.Join(", ", changes)}{trial}.");
    }

    private static string Reason(PrivateSession before, PrivateSession after) => after.IsTimeTrial && !before.IsTimeTrial
        ? $"{before.Title} becomes a 10 km time trial, same total distance."
        : after.Title != before.Title
            ? $"Same distance, new structure: {after.Title.ToLowerInvariant()}."
            : string.Create(CultureInfo.InvariantCulture, $"{before.DistanceKm:0.#} km to {after.DistanceKm:0.#} km.");
}
