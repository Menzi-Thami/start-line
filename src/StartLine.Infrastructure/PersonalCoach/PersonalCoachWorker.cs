using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StartLine.Application.Features.PersonalCoach;

namespace StartLine.Infrastructure.PersonalCoach;

/// <summary>
/// Every 15 minutes, runs the personal coach's weekly review when it's due (Monday morning, the runner's own time). Does
/// nothing at all unless the coach is switched on and pointed at a runner (<see cref="PersonalCoachOptions"/>).
/// </summary>
internal sealed partial class PersonalCoachWorker(
    IServiceScopeFactory scopes,
    IPersonalCoachSettings settings,
    TimeProvider time,
    ILogger<PersonalCoachWorker> logger) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.Enabled) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IPersonalCoach>().RunDueAsync(time.GetUtcNow(), stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                LogFailed(logger, e);
            }

            await Task.Delay(Every, time, stoppingToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Personal coach run failed.")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
