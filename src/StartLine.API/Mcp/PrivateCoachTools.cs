using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using StartLine.Application.Features.Plans;
using StartLine.Application.Features.PrivateCoachPilot;
using StartLine.Domain.Plans;

namespace StartLine.API.Mcp;

/// <summary>Owner-scoped context, previews and separately consented bounded automation.</summary>
[McpServerToolType]
internal sealed class PrivateCoachTools(IPrivateCoachPilot pilot, PrivateCoachMcpOptions options)
{
    [McpServerTool(Name = "get_coaching_context", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read the consenting owner's private plan, own check-ins, perceived effort, work-target completion, benchmarks and the current Progress/Hold/Ease assessment. No Strava data, Garmin-derived metrics or provider credentials are included.")]
    public Task<PrivateCoachPilotDto> GetCoachingContextAsync(CancellationToken cancellationToken) =>
        pilot.ReadContextAsync(assistant: true, cancellationToken);

    [McpServerTool(Name = "preview_plan_change", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Preview EaseWeek, EaseSession, ProgressSession, EaseIntensity or CalibratePaces. ProgressSession/EaseIntensity require the service's repeated comparable-workout evidence and selected future session; they adjust work pace by 3 seconds/km with the same reps/recovery. Never writes. apply_plan_change may apply when reviewRequired is false. Global pace calibration still needs owner review. Previews expire after 15 minutes.")]
    public async Task<PrivateCoachAssistantPreview> PreviewPlanChangeAsync(
        [Description("EaseWeek, EaseSession, ProgressSession, EaseIntensity or CalibratePaces. Arbitrary plan replacements and Undo are not accepted.")] string kind,
        [Description("A brief reason grounded in the owner's returned coaching context, at most 280 characters.")] string reason,
        CancellationToken cancellationToken,
        [Description("Session id from coaching context, required for EaseSession, ProgressSession or EaseIntensity.")] Guid? sessionId = null,
        [Description("Monday date of the target week, required for EaseWeek (YYYY-MM-DD).")] DateOnly? weekStart = null,
        [Description("Calibration shift in seconds per kilometre, at most 8 from the written plan: positive makes the tempo/interval pace quicker, negative makes it slower. Supported by a recent hard benchmark; always needs owner review.")] int? paceShiftSeconds = null,
        [Description("Owner-recorded benchmark id supporting a calibration preview.")] Guid? benchmarkId = null)
    {
        if (kind is not (nameof(PilotChangeKind.EaseWeek) or nameof(PilotChangeKind.EaseSession) or nameof(PilotChangeKind.CalibratePaces)
            or nameof(PilotChangeKind.ProgressSession) or nameof(PilotChangeKind.EaseIntensity))
            || !Enum.TryParse<PilotChangeKind>(kind, out var parsedKind)
            || string.IsNullOrWhiteSpace(reason) || reason.Length > 280)
        {
            throw new McpException("Use EaseWeek, EaseSession, ProgressSession, EaseIntensity or CalibratePaces and a reason of 1 to 280 characters.");
        }

        var preview = await pilot.PreviewAsync(new(parsedKind, reason, sessionId, weekStart, paceShiftSeconds, benchmarkId),
            assistant: true, cancellationToken);
        return new(preview.Token, preview.ExpiresAt, preview.Summary, preview.Reason, preview.Before, preview.Proposed,
            $"{options.AppOrigin}/?view=home#pilot-proposal={Uri.EscapeDataString(preview.Token)}",
            preview.ReviewRequired ? "Ask the owner to open reviewUrl, review and Apply. Nothing has changed."
                : "The owner permits this evidence-supported training update. Call apply_plan_change with this exact token, or open reviewUrl for manual review.",
            preview.ReviewRequired);
    }

    [McpServerTool(Name = "apply_plan_change", ReadOnly = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Apply an exact unexpired assistant preview under stored assistant-write permission. ProgressSession also requires separate AutoProgress permission and repeated comfortable, on-target evidence; EaseIntensity uses repeated missed targets. At most one automatic revision per local week. Global pace calibration needs owner review. Successful retries are idempotent. The goal, race, dates, logged runs and taper stay fixed.")]
    public Task<PrivateCoachPilotApplyDto> ApplyPlanChangeAsync(string token, CancellationToken cancellationToken) =>
        pilot.ApplyAsync(new(token), assistant: true, cancellationToken);

    [McpServerTool(Name = "set_training_availability", ReadOnly = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Record only travel dates the owner explicitly stated: make prescribed running on those future dates rest, under separate bounded-assistant permission. Dates must be within the next 14 days and before the protected taper. Never infer travel, add catch-up mileage, change gym or rebuild later weeks. Same plan and history; repeated calls do not compound changes.")]
    public Task<PrivateCoachPilotAvailabilityDto> SetTrainingAvailabilityAsync(DateOnly from, DateOnly until, string reason,
        CancellationToken cancellationToken) => pilot.ApplyAvailabilityAsync(new(from, until, reason), cancellationToken);
}

/// <summary>What an assistant gets back from a preview: the proposal and the link the owner opens to review it.</summary>
internal sealed record PrivateCoachAssistantPreview(string Token, DateTimeOffset ExpiresAt, string Summary, string Reason,
    TrainingPlanDto Before, TrainingPlanDto Proposed, string ReviewUrl, string NextStep, bool ReviewRequired);
