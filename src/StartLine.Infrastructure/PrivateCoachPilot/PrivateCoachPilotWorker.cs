using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StartLine.Application.Features.PrivateCoachPilot;

namespace StartLine.Infrastructure.PrivateCoachPilot;

/// <summary>Reviews the single consenting owner's fresh feedback without requiring a Garmin coach or an open assistant.</summary>
internal sealed partial class PrivateCoachPilotWorker(IServiceScopeFactory scopes, IPrivateCoachPilotSettings settings,
    TimeProvider time, ILogger<PrivateCoachPilotWorker> logger) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.Enabled) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // A failed save must not leave tracked changes in the next review's context.
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IPrivateCoachPilotAutoReview>()
                    .RunDueAsync(time.GetUtcNow(), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception) { LogFailed(logger, exception); }

            await Task.Delay(Every, time, stoppingToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Private coaching review failed; the next pass will retry.")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
