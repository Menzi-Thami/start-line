using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using StartLine.Application.Features.PrivateCoachPilot;

namespace StartLine.API.Controllers;

[ApiController]
[Authorize(Policy = PresentationDependencyInjection.RunnerPolicy)]
[ApiVersion(1)]
[Route("api/v{version:apiVersion}/me/private-coach-pilot")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[RequestSizeLimit(32768)]
[EnableRateLimiting(PresentationDependencyInjection.PlanRateLimitPolicy)]
public sealed class PrivateCoachPilotController(IPrivateCoachPilot pilot, IPrivateRecordingFeedback feedback) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PrivateCoachPilotDto>> Get(CancellationToken cancellationToken) =>
        Ok(await pilot.ReadContextAsync(false, cancellationToken));

    [HttpGet("assistant-package")]
    public async Task<IActionResult> AssistantPackage(CancellationToken cancellationToken)
    {
        var context = await pilot.ReadContextAsync(true, cancellationToken);
        var mcp = HttpContext.RequestServices.GetRequiredService<StartLine.API.Mcp.PrivateCoachMcpOptions>();
        return Ok(new { resource = mcp.Enabled ? mcp.ResourceUri : null, context });
    }

    [HttpPut("consent")]
    public async Task<ActionResult<PrivateCoachPilotDto>> Consent(PrivateCoachPilotConsentRequest input, CancellationToken cancellationToken) =>
        Ok(await pilot.SetConsentAsync(input, cancellationToken));

    [HttpPost("recording-feedback")]
    public async Task<ActionResult<PrivateCoachPilotDto>> RecordingFeedback(PrivateCoachPilotRecordingFeedbackRequest input, CancellationToken cancellationToken) =>
        Ok(await feedback.RecordingFeedbackAsync(input, cancellationToken));

    [HttpDelete("recording-feedback/{activityId:guid}")]
    public async Task<ActionResult<PrivateCoachPilotDto>> DeleteRecordingFeedback(Guid activityId, CancellationToken cancellationToken) =>
        Ok(await feedback.DeleteRecordingFeedbackAsync(activityId, cancellationToken));

    [HttpPost("benchmarks")]
    public async Task<ActionResult<PrivateCoachPilotDto>> Benchmark(PrivateCoachPilotBenchmarkRequest input, CancellationToken cancellationToken) =>
        Ok(await pilot.AddBenchmarkAsync(input, cancellationToken));

    [HttpDelete("benchmarks/{id:guid}")]
    public async Task<ActionResult<PrivateCoachPilotDto>> DeleteBenchmark(Guid id, CancellationToken cancellationToken) =>
        Ok(await pilot.DeleteBenchmarkAsync(id, cancellationToken));

    [HttpPost("preview")]
    public async Task<ActionResult<PrivateCoachPilotPreviewDto>> Preview(PrivateCoachPilotPreviewRequest input, CancellationToken cancellationToken) =>
        Ok(await pilot.PreviewAsync(input, false, cancellationToken));

    [HttpPost("review")]
    public async Task<ActionResult<PrivateCoachPilotPreviewDto>> Review(PrivateCoachPilotApplyRequest input, CancellationToken cancellationToken) =>
        Ok(await pilot.ReviewAsync(input, cancellationToken));

    [HttpPost("apply")]
    public async Task<ActionResult<PrivateCoachPilotApplyDto>> Apply(PrivateCoachPilotApplyRequest input, CancellationToken cancellationToken) =>
        Ok(await pilot.ApplyAsync(input, false, cancellationToken));

    [HttpPost("undo")]
    public async Task<ActionResult<PrivateCoachPilotApplyDto>> Undo(PrivateCoachPilotUndoRequest input, CancellationToken cancellationToken) =>
        Ok(await pilot.UndoAsync(input, cancellationToken));
}
