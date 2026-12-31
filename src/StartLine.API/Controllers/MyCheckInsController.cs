using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Features.CheckIns;
using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;

namespace StartLine.API.Controllers;

/// <summary>How each planned run went, in the runner's words: what the coach adjusts the plan from.</summary>
[ApiController]
[Authorize(Policy = PresentationDependencyInjection.RunnerPolicy)]
[ApiVersion(1)]
[Route("api/v{version:apiVersion}/me/plans/{planId:guid}/check-ins")]
public sealed class MyCheckInsController(IDispatcher dispatcher) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<CheckInDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> List(Guid planId, CancellationToken cancellationToken) =>
        Ok(await dispatcher.Send(new ListCheckInsQuery(planId), cancellationToken));

    /// <summary>Saves the check-in for the run planned on <c>date</c> of type <c>sessionType</c>, replacing any earlier one.</summary>
    [HttpPut("{date}/{sessionType}")]
    [EnableRateLimiting(PresentationDependencyInjection.PlanRateLimitPolicy)]
    [ProducesResponseType<CheckInDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Save(Guid planId, DateOnly date, SessionType sessionType, [FromBody] CheckInRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Ok(await dispatcher.Send(
            new SaveCheckInCommand(planId, date, sessionType, request.Status, request.Effort, request.Pain, request.PainArea, request.DistanceKm, request.Duration, request.Note, request.ActualSessionType, request.DistanceUnreported, request.ActivityId, IndependentMetrics: request.IndependentMetrics, ExpectedVersion: request.ExpectedVersion, ExpectMissing: request.ExpectMissing)
            { Soreness = request.Soreness, Ill = request.Ill, Cramps = request.Cramps },
            cancellationToken));
    }

    [HttpPut("additional/{id:guid}/{date}/{sessionType}")]
    [EnableRateLimiting(PresentationDependencyInjection.PlanRateLimitPolicy)]
    [ProducesResponseType<CheckInDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SaveAdditional(Guid planId, Guid id, DateOnly date, SessionType sessionType, [FromBody] CheckInRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Ok(await dispatcher.Send(new SaveCheckInCommand(planId, date, sessionType, request.Status, request.Effort,
            request.Pain, request.PainArea, request.DistanceKm, request.Duration, request.Note, request.ActualSessionType,
            request.DistanceUnreported, request.ActivityId, id, request.IndependentMetrics, request.ExpectedVersion, request.ExpectMissing)
        { Soreness = request.Soreness, Ill = request.Ill, Cramps = request.Cramps }, cancellationToken));
    }

    [HttpDelete("additional/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeleteAdditional(Guid planId, Guid id, CancellationToken cancellationToken, [FromQuery] string? expectedVersion = null)
    {
        await dispatcher.Send(new DeleteAdditionalRunCommand(planId, id, expectedVersion), cancellationToken);
        return NoContent();
    }

    /// <summary>
    /// Says a recording from a day without a planned run was the one planned on <c>date</c>. The plan shows it on the day it was
    /// run, ticked with that recording. Returns the tick, on the day it was run.
    /// </summary>
    [HttpPost("matches")]
    [EnableRateLimiting(PresentationDependencyInjection.PlanRateLimitPolicy)]
    [ProducesResponseType<CheckInDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Match(Guid planId, [FromBody] MatchRunRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Ok(await dispatcher.Send(new MatchRunCommand(planId, request.ActivityId, request.Date, request.SessionType), cancellationToken));
    }

    /// <summary>Takes a check-in back. A run that was matched to this day returns to the day it was planned.</summary>
    [HttpDelete("{date}/{sessionType}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid planId, DateOnly date, SessionType sessionType, CancellationToken cancellationToken, [FromQuery] string? expectedVersion = null)
    {
        await dispatcher.Send(new DeleteCheckInCommand(planId, date, sessionType, expectedVersion), cancellationToken);
        return NoContent();
    }
}

/// <param name="Date">The day the run was planned.</param>
public sealed record MatchRunRequest(Guid ActivityId, DateOnly Date, SessionType SessionType);

/// <param name="Effort">1 (very easy) to 10 (all out). Required for a run cut short or swapped; none for a skipped run; optional on a plain "Done", a tick.</param>
/// <param name="DistanceKm">Independently entered actual distance. Combining own measurements with an activity association requires IndependentMetrics.</param>
public sealed record CheckInRequest(
    CheckInStatus Status,
    int? Effort,
    PainLevel Pain = PainLevel.None,
    BodyArea? PainArea = null,
    double? DistanceKm = null,
    TimeSpan? Duration = null,
    string? Note = null,
    SessionType? ActualSessionType = null,
    bool DistanceUnreported = false,
    Guid? ActivityId = null, bool IndependentMetrics = false, string? ExpectedVersion = null, bool ExpectMissing = false,
    LegSoreness Soreness = LegSoreness.None, bool Ill = false, bool Cramps = false);
