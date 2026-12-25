using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Features.PersonalCoach;

namespace StartLine.API.Controllers;

/// <summary>The personal coach's weekly review and its suggestion, for the one runner it is switched on for. 404 for everyone else.</summary>
[ApiController]
[Authorize(Policy = PresentationDependencyInjection.RunnerPolicy)]
[ApiVersion(1)]
[Route("api/v{version:apiVersion}/me/personal-coach")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PersonalCoachController(IDispatcher dispatcher) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<PersonalCoachDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(CancellationToken cancellationToken) =>
        Ok(await dispatcher.Send(new GetPersonalCoachQuery(), cancellationToken));

    /// <summary>Accept the coach's suggestion for the week after <paramref name="weekStart"/>: the change is made to the plan now.</summary>
    [HttpPost("suggestions/{weekStart}/accept")]
    [EnableRateLimiting(PresentationDependencyInjection.PlanRateLimitPolicy)]
    [ProducesResponseType<PersonalCoachDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Accept(DateOnly weekStart, CancellationToken cancellationToken) =>
        Ok(await dispatcher.Send(new AnswerPersonalCoachSuggestionCommand(weekStart, Accept: true), cancellationToken));

    /// <summary>Decline the coach's suggestion: the plan stays as written.</summary>
    [HttpPost("suggestions/{weekStart}/decline")]
    [EnableRateLimiting(PresentationDependencyInjection.PlanRateLimitPolicy)]
    [ProducesResponseType<PersonalCoachDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Decline(DateOnly weekStart, CancellationToken cancellationToken) =>
        Ok(await dispatcher.Send(new AnswerPersonalCoachSuggestionCommand(weekStart, Accept: false), cancellationToken));

    /// <summary>Undo an accepted weekly recommendation: every session it changed goes back, while all of them are still ahead.</summary>
    [HttpPost("changes/{weekStart}/undo")]
    [EnableRateLimiting(PresentationDependencyInjection.PlanRateLimitPolicy)]
    [ProducesResponseType<PersonalCoachDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Undo(DateOnly weekStart, CancellationToken cancellationToken) =>
        Ok(await dispatcher.Send(new UndoPersonalCoachChangeCommand(weekStart), cancellationToken));
}
