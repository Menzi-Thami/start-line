using System.ComponentModel.DataAnnotations;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Features.Coaching;
using StartLine.Application.Features.MyPlans;
using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;

namespace StartLine.API.Controllers;

[ApiController]
[Authorize(Policy = PresentationDependencyInjection.RunnerPolicy)]
[ApiVersion(1)]
[Route("api/v{version:apiVersion}/me/plans")]
public sealed class MyPlansController(IDispatcher dispatcher) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<SavedPlanSummaryDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken cancellationToken) =>
        Ok(await dispatcher.Send(new ListMyPlansQuery(), cancellationToken));

    [HttpPost]
    [EnableRateLimiting(PresentationDependencyInjection.PlanRateLimitPolicy)]
    [ProducesResponseType<SavedPlanSummaryDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Save([FromBody] SavePlanCommand request, CancellationToken cancellationToken)
    {
        var saved = await dispatcher.Send(request, cancellationToken);
        return CreatedAtAction(nameof(Get), new { id = saved.Id, version = "1" }, saved);
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType<SavedPlanDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken) =>
        Ok(await dispatcher.Send(new GetMyPlanQuery(id), cancellationToken));

    /// <summary>
    /// Opens the plan with the coach's calls applied. On or after Monday, the coach makes this week's call from how last
    /// week went (check-ins and recorded runs) and keeps it: hold, ease off, step up or run as written.
    /// </summary>
    [HttpPost("{id:guid}/coach")]
    [EnableRateLimiting(PresentationDependencyInjection.PlanRateLimitPolicy)]
    [ProducesResponseType<SavedPlanDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Coach(Guid id, CancellationToken cancellationToken) =>
        Ok(await dispatcher.Send(new CoachMyPlanCommand(id), cancellationToken));

    [HttpGet("{id:guid}/coach/proposal")]
    [ProducesResponseType<CoachingProposalDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ReviewCoaching(Guid id, CancellationToken cancellationToken, [FromQuery] RecoveryReadiness recovery = RecoveryReadiness.NotReported, [FromQuery] bool includeUpgrade = false) =>
        Ok(await dispatcher.Send(new ReviewCoachingCommand(id, Recovery: recovery, IncludeUpgrade: includeUpgrade), cancellationToken));

    [HttpPost("{id:guid}/coach/focus")]
    [EnableRateLimiting(PresentationDependencyInjection.PlanRateLimitPolicy)]
    [ProducesResponseType<CoachFocusDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CoachingFocus(Guid id, [FromBody] ApplyCoachingRequest request, [FromServices] ICoachFocus focus, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(focus);
        var preview = await dispatcher.Send(new ReviewCoachingCommand(id, Recovery: request.Recovery, IncludeUpgrade: request.IncludeUpgrade), cancellationToken);
        if (!preview.CanApply || preview.UnsupportedReason is not null || preview.Token != request.Token)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "Review your latest week first.");
        }

        return Ok(await focus.ExplainAsync(preview, cancellationToken));
    }

    [HttpPost("{id:guid}/coach/apply")]
    [ProducesResponseType<CoachingProposalDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ApplyCoaching(Guid id, [FromBody] ApplyCoachingRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Ok(await dispatcher.Send(new ReviewCoachingCommand(id, request.Token, request.Recovery, IncludeUpgrade: request.IncludeUpgrade), cancellationToken));
    }

    /// <summary>Declines the reviewed suggestion: the plan stays as it is, and the answer is kept in the coaching history.</summary>
    [HttpPost("{id:guid}/coach/decline")]
    [ProducesResponseType<CoachingProposalDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeclineCoaching(Guid id, [FromBody] ApplyCoachingRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Ok(await dispatcher.Send(new ReviewCoachingCommand(id, request.Token, request.Recovery, Decline: true, IncludeUpgrade: request.IncludeUpgrade), cancellationToken));
    }

    /// <summary>The goal the rules suggest, faster or slower, with the plan it would give. Nothing changes.</summary>
    [HttpGet("{id:guid}/goal/proposal")]
    [ProducesResponseType<GoalReviewDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ReviewGoal(Guid id, CancellationToken cancellationToken) =>
        Ok(await dispatcher.Send(new ReviewGoalCommand(id), cancellationToken));

    /// <summary>Takes the previewed goal: the same plan, race, days and history, with the training from its new time.</summary>
    [HttpPost("{id:guid}/goal/apply")]
    [ProducesResponseType<GoalReviewDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ApplyGoal(Guid id, [FromBody] ChosenFinishRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Token is null && request.ChosenAim is null) return BadRequest();
        return Ok(await dispatcher.Send(new ReviewGoalCommand(id, request.Token, ChosenAim: request.ChosenAim), cancellationToken));
    }

    /// <summary>Keeps the current goal. It isn't suggested again, on any device, until the evidence has clearly moved.</summary>
    [HttpPost("{id:guid}/goal/decline")]
    [ProducesResponseType<GoalReviewDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeclineGoal(Guid id, [FromBody] ApplyGoalRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Ok(await dispatcher.Send(new ReviewGoalCommand(id, request.Token, Decline: true), cancellationToken));
    }

    /// <summary>
    /// How hard the plan is, whether that can change now, and the level that suits what the runner does. The suggestion can come
    /// from synced runs, so it's worked out on each read and never stored.
    /// </summary>
    [HttpGet("{id:guid}/level")]
    [ProducesResponseType<PlanLevelDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Level(Guid id, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await dispatcher.Send(new GetPlanLevelQuery(id), cancellationToken));
    }

    /// <summary>Shows the rest of the plan easier or harder, from next Monday. Nothing is saved.</summary>
    [HttpPost("{id:guid}/level/preview")]
    [EnableRateLimiting(PresentationDependencyInjection.PlanRateLimitPolicy)]
    [RequestSizeLimit(16 * 1024)]
    [ProducesResponseType<LevelPreviewDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> PreviewLevel(Guid id, [FromBody] LevelRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Response.Headers.CacheControl = "no-store";
        return Ok(await dispatcher.Send(new PreviewLevelCommand(id, request.Level, request.Workouts), cancellationToken));
    }

    /// <summary>Takes exactly the previewed level: the same race, goal, days and history; 409 when the plan changed since.</summary>
    [HttpPost("{id:guid}/level/apply")]
    [EnableRateLimiting(PresentationDependencyInjection.PlanRateLimitPolicy)]
    [RequestSizeLimit(16 * 1024)]
    [ProducesResponseType<SavedPlanDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ApplyLevel(Guid id, [FromBody] ApplyLevelRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Response.Headers.CacheControl = "no-store";
        return Ok(await dispatcher.Send(new ChangeLevelCommand(id, request.Level, request.Workouts, request.Token), cancellationToken));
    }

    /// <summary>How the runner has progressed over the last 4, 8 or 12 weeks against the same span before, worked out on each read.</summary>
    [HttpGet("{id:guid}/progress")]
    [ProducesResponseType<ProgressStoryDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Progress(Guid id, CancellationToken cancellationToken, [FromQuery] int weeks = 12)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await dispatcher.Send(new GetProgressStoryQuery(id, weeks), cancellationToken));
    }

    /// <summary>Load, consistency and easy-pace trends, worked out on each read, and the latest answers to the weekly coach.</summary>
    [HttpGet("{id:guid}/insights")]
    [ProducesResponseType<TrainingInsightsDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Insights(Guid id, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await dispatcher.Send(new GetTrainingInsightsQuery(id), cancellationToken));
    }

    /// <summary>
    /// Planned sessions a Strava run Taperday holds now completes, worked out on each read and never stored: each lapses with
    /// the cached run. The runner's own check-in always wins; a skipped session with a matching run comes back as a conflict.
    /// </summary>
    [HttpGet("{id:guid}/strava-completions")]
    [ProducesResponseType<IReadOnlyList<SyncedCompletionDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> StravaCompletions(Guid id, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await dispatcher.Send(new GetSyncedCompletionsQuery(id), cancellationToken));
    }

    /// <summary>
    /// The race time the runner's recent hard efforts point to, found in their recordings without marking a run as a race.
    /// Worked out on each read and never stored. It changes nothing in the plan.
    /// </summary>
    [HttpGet("{id:guid}/outlook")]
    [ProducesResponseType<PerformanceOutlookDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Outlook(Guid id, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await dispatcher.Send(new GetPerformanceOutlookQuery(id), cancellationToken));
    }

    /// <summary>Saves the finish the runner dreams of with their plan, on every device; null clears it. Training doesn't change.</summary>
    [HttpPut("{id:guid}/race-aim")]
    [ProducesResponseType<RaceAimDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetRaceAim(Guid id, [FromBody] RaceAimDto request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Ok(await dispatcher.Send(new SetRaceAimCommand(id, request.Aim, request.TrainFrom, request.Stamp), cancellationToken));
    }

    /// <summary>What training for this finish would change in a private marathon plan. Nothing is saved.</summary>
    [HttpPost("{id:guid}/race-aim/preview")]
    [ProducesResponseType<RaceAimPreviewDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> PreviewRaceAim(Guid id, [FromBody] RaceAimDto request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Response.Headers.CacheControl = "no-store";
        return Ok(await dispatcher.Send(new PreviewRaceAimQuery(id, request.Aim, request.TrainFrom), cancellationToken));
    }

    /// <summary>Previews what a situation (a missed run, a short day, travel, illness, moving the long run) would change.</summary>
    [HttpPost("{id:guid}/life-happens/preview")]
    [ProducesResponseType<LifeProposalDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> PreviewLifeChange(Guid id, [FromBody] LifeChange change, CancellationToken cancellationToken) =>
        Ok(await dispatcher.Send(new LifeHappensCommand(id, change), cancellationToken));

    /// <summary>Applies exactly the previewed change; 409 when the plan or running changed since.</summary>
    [HttpPost("{id:guid}/life-happens/apply")]
    [ProducesResponseType<LifeProposalDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ApplyLifeChange(Guid id, [FromBody] ApplyLifeChangeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Ok(await dispatcher.Send(new LifeHappensCommand(id, request.Change, request.Token), cancellationToken));
    }

    /// <summary>Shows what a break would do to the plan, the way back and the goal. Nothing is saved.</summary>
    [HttpPost("{id:guid}/breaks/preview")]
    [ProducesResponseType<BreakPreviewDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> PreviewBreak(Guid id, [FromBody] BreakRequest request, CancellationToken cancellationToken) =>
        Ok(await dispatcher.Send(new PlanBreakCommand(id, request), cancellationToken));

    /// <summary>Saves exactly the previewed break, or change to one (an early return, an extension); 409 when the plan or running changed since.</summary>
    [HttpPost("{id:guid}/breaks")]
    [ProducesResponseType<BreakPreviewDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SaveBreak(Guid id, [FromBody] SaveBreakRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Ok(await dispatcher.Send(new PlanBreakCommand(id, request.Break, request.Token), cancellationToken));
    }

    /// <summary>Takes back a break that hasn't started. The plan is as it was.</summary>
    [HttpDelete("{id:guid}/breaks/{breakId:guid}")]
    [ProducesResponseType<SavedPlanDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CancelBreak(Guid id, Guid breakId, CancellationToken cancellationToken) =>
        Ok(await dispatcher.Send(new CancelBreakCommand(id, breakId), cancellationToken));

    /// <summary>The runner is back from a break and ready to train.</summary>
    [HttpPost("{id:guid}/breaks/{breakId:guid}/welcome-back")]
    [ProducesResponseType<SavedPlanDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> WelcomeBack(Guid id, Guid breakId, CancellationToken cancellationToken) =>
        Ok(await dispatcher.Send(new WelcomeBackCommand(id, breakId), cancellationToken));

    /// <summary>Puts upcoming days back as the plan first wrote them; a moved session comes back whole.</summary>
    [HttpPost("{id:guid}/adjustments/restore")]
    [ProducesResponseType<SavedPlanDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RestoreSessions(Guid id, [FromBody] RestoreSessionsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Ok(await dispatcher.Send(new RestoreSessionsCommand(id, request.Dates), cancellationToken));
    }

    /// <summary>
    /// Previews an exact change to one upcoming run (a time, a distance or a pace), checked by Taperday's training rules. Nothing
    /// is saved. Rules only: no AI and no feature flag (docs/flexible-training-week.md).
    /// </summary>
    [HttpPost("{id:guid}/session-adjustment/preview")]
    [ProducesResponseType<SessionAdjustmentDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> PreviewSessionAdjustment(Guid id, [FromBody] SessionAdjustmentRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Ok(await dispatcher.Send(new AdjustSessionCommand(id, request), cancellationToken));
    }

    /// <summary>Applies exactly the previewed change; 409 when the plan, the runner's check-ins or the day changed since.</summary>
    [HttpPost("{id:guid}/session-adjustment/apply")]
    [ProducesResponseType<SessionAdjustmentDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ApplySessionAdjustment(Guid id, [FromBody] ApplySessionAdjustmentRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Ok(await dispatcher.Send(new AdjustSessionCommand(id, request.Request, request.Token), cancellationToken));
    }

    /// <param name="reported">Only what the runner reported counts: days without a check-in aren't treated as missed.</param>
    [HttpGet("{id:guid}/remaining-week/proposal")]
    [ProducesResponseType<RemainingWeekProposalDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ReviewRemainingWeek(Guid id, [FromQuery] bool reported = false, CancellationToken cancellationToken = default) =>
        Ok(await dispatcher.Send(new ReviewRemainingWeekCommand(id, ReportedOnly: reported), cancellationToken));

    [HttpPost("{id:guid}/remaining-week/apply")]
    [ProducesResponseType<RemainingWeekProposalDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ApplyRemainingWeek(Guid id, [FromBody] ApplyRemainingWeekRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Ok(await dispatcher.Send(new ReviewRemainingWeekCommand(id, request.Token, request.Reported), cancellationToken));
    }

    /// <summary>Makes a past plan the current one again. The plan that was current becomes a past plan.</summary>
    [HttpPost("{id:guid}/restore")]
    [ProducesResponseType<SavedPlanSummaryDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Restore(Guid id, CancellationToken cancellationToken) =>
        Ok(await dispatcher.Send(new RestoreMyPlanCommand(id), cancellationToken));

    /// <summary>
    /// "Replan from here": rebuilds the current plan from <c>replanFrom</c> after missed training, illness, injury or
    /// running less than planned. The weeks before stay as they were; the race date and goal don't change.
    /// </summary>
    [HttpPost("{id:guid}/replan")]
    [EnableRateLimiting(PresentationDependencyInjection.PlanRateLimitPolicy)]
    [ProducesResponseType<SavedPlanDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Replan(Guid id, [FromBody] ReplanRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Ok(await dispatcher.Send(new ReplanMyPlanCommand(id, request.ReplanFrom, request.Setback, request.RecentWeeklyKm), cancellationToken));
    }

    /// <summary>Undoes the replan: the plan is back as first built.</summary>
    [HttpDelete("{id:guid}/replan")]
    [ProducesResponseType<SavedPlanDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UndoReplan(Guid id, CancellationToken cancellationToken) =>
        Ok(await dispatcher.Send(new ReplanMyPlanCommand(id, null, null, null), cancellationToken));

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        await dispatcher.Send(new DeleteMyPlanCommand(id), cancellationToken);
        return NoContent();
    }
}

/// <param name="ReplanFrom">The runner's local date: the plan is rebuilt from the Monday after it.</param>
/// <param name="RecentWeeklyKm">What the runner ran last week. Required when they're behind.</param>
public sealed record ReplanRequest(DateOnly ReplanFrom, Setback Setback, double? RecentWeeklyKm);

public sealed record ApplyCoachingRequest([Required, StringLength(64, MinimumLength = 64)] string Token, RecoveryReadiness Recovery = RecoveryReadiness.NotReported, bool IncludeUpgrade = false);

/// <param name="Workouts">How hard the hard sessions are, only when it isn't the same as the level.</param>
public sealed record LevelRequest([Required] TrainingLevel? Level, TrainingLevel? Workouts = null);

public sealed record ApplyLevelRequest([Required] TrainingLevel? Level, [Required, StringLength(64, MinimumLength = 64)] string Token, TrainingLevel? Workouts = null);

public sealed record ApplyGoalRequest([Required, StringLength(64, MinimumLength = 64)] string Token);

/// <param name="Reported">The same mode as the preview the runner saw.</param>
public sealed record ApplyRemainingWeekRequest([Required, StringLength(64, MinimumLength = 64)] string Token, bool Reported = false);

public sealed record SaveBreakRequest([Required] BreakRequest Break, [Required, StringLength(64, MinimumLength = 64)] string Token);

public sealed record ApplyLifeChangeRequest([Required] LifeChange Change, [Required, StringLength(64, MinimumLength = 64)] string Token);

public sealed record RestoreSessionsRequest([Required] IReadOnlyList<DateOnly> Dates);

public sealed record ApplySessionAdjustmentRequest([Required] SessionAdjustmentRequest Request, [Required, StringLength(64, MinimumLength = 64)] string Token);

public sealed record ChosenFinishRequest([StringLength(64, MinimumLength = 64)] string? Token = null, TimeSpan? ChosenAim = null);
