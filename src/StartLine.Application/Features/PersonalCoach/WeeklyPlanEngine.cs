using System.Globalization;
using StartLine.Domain.Coaching;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;

namespace StartLine.Application.Features.PersonalCoach;

public enum WeeklyPlanOperation { SetDistance, LongRunFormat, ReduceLowerBody }

/// <summary>A session the provider may change, under a reference that only means something inside one request.</summary>
public sealed record WeeklyPlanSlot(string Ref, string Day, string Type, double Km, double WorkMinutes, bool LowerBodyGym, IReadOnlyList<string> Operations);

/// <summary>
/// Everything a provider sees: numbers and categories only. No names, email, stable ids, routes, raw traces, free text,
/// credentials, or anything synced from Strava (the evidence comes from the runner's own watch).
/// </summary>
public sealed record WeeklyPlanRequest(int DaysToRace, double WeekKm, double? RecentWeeklyKm, double? LongestRecentKm, double? MaxWeekKm,
    bool NoIncrease, string Speed, string Endurance, double? Decoupling, string Recovery, int RecoveryObservations, double? ToleratedCarbsPerHour,
    IReadOnlyList<WeeklyPlanSlot> Slots);

public sealed record WeeklyPlanCandidateEdit(string Ref, WeeklyPlanOperation Operation, double? Km, LongRunFormat? Format);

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
    public static WeeklyPlanRequest Request(WeeklyEvidence evidence, WeeklyAssessment assessment, ProposalLimits limits, out IReadOnlyDictionary<string, PrivateSession> refs)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(assessment);
        ArgumentNullException.ThrowIfNull(limits);
        var map = new Dictionary<string, PrivateSession>();
        var slots = new List<WeeklyPlanSlot>();
        foreach (var session in evidence.Plan.Sessions.Where(s => s.Date > evidence.Today && s.Date >= evidence.ForWeek && s.Date < evidence.ForWeek.AddDays(7)
            && s.Type != SessionType.Race && !evidence.ProtectedDates.Contains(s.Date)).OrderBy(s => s.Date).ThenBy(s => s.Type))
        {
            var key = string.Create(CultureInfo.InvariantCulture, $"s{map.Count + 1}");
            map[key] = session;
            var lowerGym = session is { Type: SessionType.Strength, Gym: GymClass.Lower };
            var operations = new List<string>();
            if (lowerGym) operations.Add(nameof(WeeklyPlanOperation.ReduceLowerBody));
            else if (session.Type != SessionType.Strength)
            {
                if (session.Steps.Any(s => s.Zone is Domain.Running.PaceZone.Easy or Domain.Running.PaceZone.LongRun && s.DistanceKm is not null)) operations.Add(nameof(WeeklyPlanOperation.SetDistance));
                if (Domain.Coaching.WeeklyAssessments.IsLong(session.Type)) operations.Add(nameof(WeeklyPlanOperation.LongRunFormat));
            }
            if (operations.Count == 0) continue;
            slots.Add(new WeeklyPlanSlot(key, session.Date.DayOfWeek.ToString(), session.Type.ToString(), session.DistanceKm,
                Math.Round(WeeklyOperations.WorkMinutes(session), 1), lowerGym, operations));
        }

        refs = map;
        double? maxWeek = limits.RecentWeeklyKm is { } recent && !limits.NoIncrease ? Math.Round(recent * WeeklyProposalRules.WeeklyGrowth, 1) : null;
        return new WeeklyPlanRequest(limits.RaceDate.DayNumber - evidence.ForWeek.DayNumber, WeeklyPlanner.WeekKm(evidence.Plan, evidence.ForWeek),
            limits.RecentWeeklyKm, limits.LongestRecentKm, maxWeek, limits.NoIncrease, assessment.Speed.Status.ToString(), assessment.Endurance.Status.ToString(),
            assessment.Endurance.Decoupling, assessment.Recovery.Status.ToString(), assessment.Recovery.Observations,
            assessment.Fuel.LatestTolerated?.CarbsPerHour, slots);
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
            var after = edit switch
            {
                { Operation: WeeklyPlanOperation.SetDistance, Km: { } km } when double.IsFinite(km) && km is > 0 and <= WeeklyOperations.MaxLongRunKm
                    => WeeklyOperations.WithDistance(session, Math.Round(km, 1)),
                { Operation: WeeklyPlanOperation.LongRunFormat, Format: { } f } when Enum.IsDefined(f) => WeeklyOperations.AsLongRun(session, f, evidence.Plan.Paces),
                { Operation: WeeklyPlanOperation.ReduceLowerBody } => WeeklyOperations.ReduceLowerBody(session),
                _ => throw new DomainException("invalid_operation"),
            };
            if (edit.Operation == WeeklyPlanOperation.LongRunFormat) format = edit.Format;
            edits.Add(new SessionEdit(session.Id, session, after, Reason(session, after)));
        }

        var revised = evidence.Plan with { Sessions = [.. evidence.Plan.Sessions.Select(s => edits.SingleOrDefault(e => e.SessionId == s.Id)?.After ?? s)] };
        return new WeeklyProposal(WeeklyProposal.CurrentVersion, evidence.ForWeek, planStamp, WeeklyPlanner.EvidenceStamp(evidence), ProposalSource.Provider,
            evidence.ForWeek.AddDays(WeeklyPlanner.ExpiryDays), [assessment.Endurance.Summary, assessment.Speed.Summary, .. assessment.Recovery.Reasons],
            assessment.Coverage, WeeklyPlanner.Goal(evidence, assessment), edits, WeeklyPlanner.WeekKm(evidence.Plan, evidence.ForWeek), WeeklyPlanner.WeekKm(revised, evidence.ForWeek))
        {
            LongRun = format,
        };
    }

    /// <summary>A short line for the card: the week's total and how many sessions change.</summary>
    public static string Summary(WeeklyProposal proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        var runs = proposal.Edits.Count(e => e.Before.Type != SessionType.Strength);
        var gym = proposal.Edits.Count - runs;
        var parts = new List<string>();
        if (runs > 0) parts.Add(runs == 1 ? "1 run adjusted" : $"{runs} runs adjusted");
        if (gym > 0) parts.Add(gym == 1 ? "1 gym session lighter" : $"{gym} gym sessions lighter");
        return string.Create(CultureInfo.InvariantCulture,
            $"Week of {proposal.ForWeek:d MMM}: {proposal.WeekKmBefore:0.#} km to {proposal.WeekKmAfter:0.#} km, {string.Join(", ", parts)}.");
    }

    private static string Reason(PrivateSession before, PrivateSession after) => before.Type == SessionType.Strength
        ? "Lighter legs work around a key run."
        : after.Title != before.Title
            ? $"Same distance, new structure: {after.Title.ToLowerInvariant()}."
            : string.Create(CultureInfo.InvariantCulture, $"{before.DistanceKm:0.#} km to {after.DistanceKm:0.#} km.");
}
