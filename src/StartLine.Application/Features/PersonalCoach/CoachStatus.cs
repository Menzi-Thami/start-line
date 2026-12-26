using Microsoft.EntityFrameworkCore;
using StartLine.Application.Common;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.Account;
using StartLine.Application.Features.Coaching;
using StartLine.Application.Features.PrivateCoachPilot;
using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;

namespace StartLine.Application.Features.PersonalCoach;

/// <summary>
/// The owner's view of whether each part of their coach is switched on and working. Names and yes/no only: never a key,
/// token or runner ID. <paramref name="LastOutcome"/> is the weekly engine's reason code for its latest review.
/// </summary>
public sealed record CoachStatusDto(
    bool CoachOn,
    bool WeeklyEngineOn,
    bool GarminConfigured,
    bool AiConfigured,
    string? AiModel,
    bool PilotOn,
    bool AssistantConsent,
    bool PrivatePlan,
    DateOnly? LastReviewWeek,
    DateTimeOffset? LastReviewAt,
    string? LastOutcome,
    DateOnly? LastAiReviewWeek,
    bool AiWillRun);

/// <summary>
/// A live check's result and when. Reason codes: ok, not_configured, no_credit, payment_required, key_refused, model_unavailable, rate_limited,
/// outage, timeout, rejected, refused, malformed, unavailable.
/// </summary>
public sealed record CoachCheckDto(string Check, string Outcome, DateTimeOffset At, int? Runs = null);

public sealed record GetCoachStatusQuery : IRequest<CoachStatusDto>;

public sealed record CheckCoachAiCommand : IRequest<CoachCheckDto>;

public sealed record CheckCoachGarminCommand : IRequest<CoachCheckDto>;

internal static class CoachOwner
{
    /// <summary>Only the runner the coach is configured for; everyone else gets 404, as for the coach itself.</summary>
    public static async Task<Domain.Runners.Runner> RequireAsync(CurrentRunner current, IPersonalCoachSettings settings, CancellationToken cancellationToken)
    {
        var runner = await current.RequireAsync(cancellationToken);
        if (settings.RunnerId != runner.Id || !runner.PrivatePrescriptionsEnabled) throw new NotFoundException("Personal coach", "me");
        return runner;
    }
}

internal sealed class GetCoachStatusHandler(IApplicationDbContext db, CurrentRunner current, IPersonalCoachSettings settings, IPrivateCoachPilotSettings pilot)
    : IRequestHandler<GetCoachStatusQuery, CoachStatusDto>
{
    public async Task<CoachStatusDto> Handle(GetCoachStatusQuery request, CancellationToken cancellationToken)
    {
        var runner = await CoachOwner.RequireAsync(current, settings, cancellationToken);
        var plan = await db.SavedPlans.AsNoTracking().Where(p => p.RunnerId == runner.Id && p.Status == SavedPlanStatus.Active)
            .Select(p => new { p.Id, p.PilotConsent, Private = p.Prescription != null }).SingleOrDefaultAsync(cancellationToken);
        var weeks = plan is null ? [] : await db.PersonalCoachWeeks.AsNoTracking()
            .Where(w => w.RunnerId == runner.Id && w.SavedPlanId == plan.Id && w.Status == PersonalCoachWeekStatus.Done)
            .OrderByDescending(w => w.WeekStart).Take(12).Select(w => new { w.WeekStart, w.CompletedAt, w.Review }).ToListAsync(cancellationToken);
        var pilotOn = pilot.Enabled && pilot.RunnerId == runner.Id;
        var consent = plan?.PilotConsent.AssistantAccess == true;
        var latest = weeks.FirstOrDefault();
        return new CoachStatusDto(settings.Enabled, settings.WeeklyPlans, settings.Enabled, settings.AiConfigured, settings.AiModel, pilotOn, consent,
            plan?.Private == true, latest?.WeekStart, latest?.CompletedAt, latest?.Review?.WeeklyOutcome,
            weeks.FirstOrDefault(w => w.Review?.WeeklyOutcome == "provider_used")?.WeekStart,
            settings.Enabled && settings.WeeklyPlans && settings.AiConfigured && pilotOn && consent && plan?.Private == true);
    }
}

/// <summary>
/// Sends the provider one synthetic week (no runner data at all) to prove the key, model and schema work. Nothing is
/// stored and no plan is read. Costs one small request.
/// </summary>
internal sealed class CheckCoachAiHandler(CurrentRunner current, IPersonalCoachSettings settings, IWeeklyPlanAdvisor advisor, TimeProvider time)
    : IRequestHandler<CheckCoachAiCommand, CoachCheckDto>
{
    internal static readonly WeeklyPlanRequest Synthetic = new(70, 40, 40, 20, 44, false, "Holding", "Building", null, "Good", 28, false, false, 42,
        [new WeeklyPlanSlot("s1", "Wednesday", "Easy", 8, 0, ["SetDistance"]), new WeeklyPlanSlot("s2", "Sunday", "LongRun", 20, 0, ["SetDistance", "LongRunFormat"])]);

    public async Task<CoachCheckDto> Handle(CheckCoachAiCommand request, CancellationToken cancellationToken)
    {
        await CoachOwner.RequireAsync(current, settings, cancellationToken);
        var advice = await advisor.ProposeAsync(Synthetic, cancellationToken);
        return new CoachCheckDto("ai", advice.Outcome, time.GetUtcNow());
    }
}

/// <summary>Reads the last seven days from the runner's Garmin account to prove the key works. Nothing is stored.</summary>
internal sealed class CheckCoachGarminHandler(CurrentRunner current, IPersonalCoachSettings settings, IPersonalTrainingData data, TimeProvider time)
    : IRequestHandler<CheckCoachGarminCommand, CoachCheckDto>
{
    public async Task<CoachCheckDto> Handle(CheckCoachGarminCommand request, CancellationToken cancellationToken)
    {
        var runner = await CoachOwner.RequireAsync(current, settings, cancellationToken);
        if (!settings.Enabled) return new CoachCheckDto("garmin", "not_configured", time.GetUtcNow());
        var today = CoachCalls.LocalToday(runner, time);
        try
        {
            var read = await data.ReadAsync(today.AddDays(-7), today, cancellationToken);
            return new CoachCheckDto("garmin", "ok", time.GetUtcNow(), read.Runs.Count);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested && e is HttpRequestException or TaskCanceledException or TimeoutException or InvalidOperationException)
        {
            return new CoachCheckDto("garmin", GarminReason(e), time.GetUtcNow());
        }
    }

    /// <summary>A refused key is the runner's to fix; an outage or timeout is Garmin's and usually passes.</summary>
    internal static string GarminReason(Exception error) => error switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden } => "key_refused",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests } => "rate_limited",
        HttpRequestException { StatusCode: { } status } when (int)status >= 500 => "outage",
        HttpRequestException { StatusCode: null } => "outage",
        TaskCanceledException or TimeoutException => "timeout",
        _ => "unavailable",
    };
}

/// <summary>
/// What the weekly coach currently says, in numbers and codes only, so the owner pilot and its MCP tools read the same
/// verdict as Home and never contradict it. No free text, no IDs.
/// </summary>
public sealed record WeeklyCoachView(
    DateOnly? ReviewedWeek,
    string? Verdict,
    string Recommendation,
    double? WeekKmBefore,
    double? WeekKmAfter,
    int Edits,
    bool IncreasesPaused,
    int GoalSeconds,
    int? EstimateFastSeconds,
    int? EstimateSlowSeconds,
    string? Confidence,
    int? TestPaceSecondsPerKm,
    bool TrialNeeded,
    bool QualifyingLongRunNeeded);

internal static class WeeklyCoachConsistency
{
    public static async Task<WeeklyCoachView> ViewAsync(IApplicationDbContext db, SavedPlan saved, DateOnly today, CancellationToken cancellationToken)
    {
        var reviews = await db.PersonalCoachWeeks.AsNoTracking()
            .Where(w => w.RunnerId == saved.RunnerId && w.SavedPlanId == saved.Id && w.Status == PersonalCoachWeekStatus.Done)
            .OrderByDescending(w => w.WeekStart).Take(2).Select(w => w.Review).ToListAsync(cancellationToken);
        var latest = reviews.FirstOrDefault();
        var paused = await IncreasesPausedAsync(db, saved, latest, today, cancellationToken);
        var suggestion = GetPersonalCoachHandler.Suggestion(latest, today);
        var status = suggestion?.Status ?? "None";
        if (status == "Pending" && latest is { Change.Kind: CoachChangeKind.WeeklyPlan }
            && await GetPersonalCoachHandler.WeeklyPlanStillHoldsAsync(db, saved, latest, today, cancellationToken) is null)
            status = "NeedsReview";
        var race = saved.Prescription!.Sessions.Single(s => s.Type == SessionType.Race);
        var deadline = race.Date.AddDays(-WeeklyPlanner.AssessmentDeadlineDays);
        var evidence = new WeeklyEvidence(today, today, saved.Prescription, [.. reviews.OfType<PersonalWeekReview>()], [], [], [], new HashSet<DateOnly>(),
            (int)saved.Inputs.GoalTime.TotalSeconds);
        var marathon = Math.Abs(race.DistanceKm - 42.195) < 0.1 && today <= deadline;
        var (trial, longRun) = WeeklyPlanner.Qualifying(evidence, deadline);
        var goal = latest?.Proposal?.Goal;
        return new WeeklyCoachView(latest?.WeekStart, paused ? nameof(PersonalVerdict.Hold) : latest?.Verdict.ToString(), status,
            latest?.Proposal?.WeekKmBefore, latest?.Proposal?.WeekKmAfter, latest?.Proposal?.Edits.Count ?? 0, paused,
            (int)saved.Inputs.GoalTime.TotalSeconds, goal?.EstimateFastSeconds, goal?.EstimateSlowSeconds, goal?.Confidence, goal?.TestPaceSecondsPerKm,
            marathon && !trial, marathon && !longRun);
    }

    /// <summary>
    /// Increases are paused when the latest review eased, its recommendation was checked under a hold, or the runner has
    /// since reported pain, illness, heavy soreness, cramps or a harder-than-planned run.
    /// </summary>
    public static async Task<bool> IncreasesPausedAsync(IApplicationDbContext db, SavedPlan saved, PersonalWeekReview? latest, DateOnly today,
        CancellationToken cancellationToken) =>
        latest is { Verdict: PersonalVerdict.Ease } || latest?.Proposal?.Limits?.NoIncrease == true
        || await GetPersonalCoachHandler.FeedbackBlocksProgressionAsync(db, saved, latest?.WeekStart ?? today.AddDays(-7), today, cancellationToken);
}
