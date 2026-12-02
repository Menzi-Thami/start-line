using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Features.Workouts;
using StartLine.Domain.Plans;

namespace StartLine.API.Controllers;

/// <summary>Getting a planned run onto a watch: a .FIT workout file now, Garmin Connect once it's approved.</summary>
[ApiController]
[Authorize(Policy = PresentationDependencyInjection.RunnerPolicy)]
[ApiVersion(1)]
[Route("api/v{version:apiVersion}/me")]
public sealed class MyWorkoutsController(IDispatcher dispatcher) : ControllerBase
{
    /// <summary>One of the runner's own planned runs as a .FIT workout file, built on the server from the saved plan.</summary>
    [HttpGet("plans/{id:guid}/sessions/{date}/{type}/workout.fit")]
    [EnableRateLimiting(PresentationDependencyInjection.PlanRateLimitPolicy)]
    [ProducesResponseType<FileContentResult>(StatusCodes.Status200OK, WorkoutFileDto.FitContentType)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> WorkoutFile(Guid id, DateOnly date, SessionType type, CancellationToken cancellationToken)
    {
        var file = await dispatcher.Send(new GetWorkoutFileQuery(id, date, type), cancellationToken);
        Response.Headers.CacheControl = "no-store";
        return File(file.Content, file.ContentType, file.FileName);
    }

    /// <summary>What's on offer: the file download always; sending to Garmin only once it's live, with the reason if not.</summary>
    [HttpGet("workout-delivery")]
    [ProducesResponseType<WorkoutDeliveryDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Delivery(CancellationToken cancellationToken) =>
        Ok(await dispatcher.Send(new GetWorkoutDeliveryQuery(), cancellationToken));
}
