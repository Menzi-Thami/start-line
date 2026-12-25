using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using StartLine.Application.Features.Plans;
using StartLine.Application.Features.PrivateCoachPilot;
using StartLine.Domain.Plans;

namespace StartLine.API.Mcp;

/// <summary>Two read-only operations; only the owner app can approve or write a plan change.</summary>
[McpServerToolType]
internal sealed class PrivateCoachTools(IPrivateCoachPilot pilot, PrivateCoachMcpOptions options)
{
    [McpServerTool(Name = "get_coaching_context", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read the consenting owner's private plan, own check-ins, perceived effort and benchmarks. May include up to six completed Garmin weekly summaries for the opted-in owner. weeklyCoach is the background weekly coach's current verdict, pending recommendation and goal outlook: agree with it, and never suggest increases while increasesPaused is true. Compare dates and matched sessions; missing data is unknown. No synced Strava data or provider credentials.")]
    public Task<PrivateCoachPilotDto> GetCoachingContextAsync(CancellationToken cancellationToken) =>
        pilot.ReadContextAsync(assistant: true, cancellationToken);

    [McpServerTool(Name = "preview_plan_change", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Preview a bounded EaseWeek, EaseSession or CalibratePaces change. Never writes the plan. Quicker paces are refused while the weekly coach has paused increases. Every proposal needs the owner to review and approve in Taperday; a preview is not approval. Give the owner the returned reviewUrl: it opens this exact proposal in Taperday for 15 minutes.")]
    public async Task<PrivateCoachAssistantPreview> PreviewPlanChangeAsync(
        [Description("EaseWeek, EaseSession or CalibratePaces. Arbitrary plan replacements and Undo are not accepted.")] string kind,
        [Description("A brief reason grounded in the owner's returned coaching context, at most 280 characters.")] string reason,
        CancellationToken cancellationToken,
        [Description("Session id from coaching context, required for EaseSession.")] Guid? sessionId = null,
        [Description("Monday date of the target week, required for EaseWeek (YYYY-MM-DD).")] DateOnly? weekStart = null,
        [Description("Calibration shift in seconds per kilometre, at most 8 from the written plan: positive makes the tempo/interval pace quicker, negative makes it slower. Supported by a recent hard benchmark; always needs owner review.")] int? paceShiftSeconds = null,
        [Description("Owner-recorded benchmark id supporting a calibration preview.")] Guid? benchmarkId = null)
    {
        if (kind is not (nameof(PilotChangeKind.EaseWeek) or nameof(PilotChangeKind.EaseSession) or nameof(PilotChangeKind.CalibratePaces))
            || !Enum.TryParse<PilotChangeKind>(kind, out var parsedKind)
            || string.IsNullOrWhiteSpace(reason) || reason.Length > 280)
        {
            throw new McpException("Use EaseWeek, EaseSession or CalibratePaces and a reason of 1 to 280 characters.");
        }

        var preview = await pilot.PreviewAsync(new(parsedKind, reason, sessionId, weekStart, paceShiftSeconds, benchmarkId),
            assistant: true, cancellationToken);
        return new(preview.Token, preview.ExpiresAt, preview.Summary, preview.Reason, preview.Before, preview.Proposed,
            $"{options.AppOrigin}/?view=home#pilot-proposal={Uri.EscapeDataString(preview.Token)}",
            "Ask the owner to open reviewUrl while signed in to Taperday, check the change and choose Apply. Nothing changes until they do.");
    }
}

/// <summary>What an assistant gets back from a preview: the proposal and the link the owner opens to review it.</summary>
internal sealed record PrivateCoachAssistantPreview(string Token, DateTimeOffset ExpiresAt, string Summary, string Reason,
    TrainingPlanDto Before, TrainingPlanDto Proposed, string ReviewUrl, string NextStep);
