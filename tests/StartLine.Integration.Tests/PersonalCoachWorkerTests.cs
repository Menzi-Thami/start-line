using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StartLine.Application.Features.PersonalCoach;
using StartLine.Infrastructure.PersonalCoach;

namespace StartLine.Integration.Tests;

public class PersonalCoachWorkerTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_request_timeout_does_not_stop_the_worker_even_when_resolving_the_coach(bool duringResolution)
    {
        var clock = new WorkerClock();
        TaskCompletionSource nextPass = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        var coach = new SyntheticCoach(_ =>
        {
            if (!duringResolution && Interlocked.Increment(ref attempts) == 1) throw RequestTimeout();
            nextPass.TrySetResult();
            return Task.FromResult(false);
        });
        await using var services = new ServiceCollection().AddScoped<IPersonalCoach>(_ =>
        {
            if (duringResolution && Interlocked.Increment(ref attempts) == 1) throw RequestTimeout();
            return coach;
        }).BuildServiceProvider();
        using var worker = new PersonalCoachWorker(services.GetRequiredService<IServiceScopeFactory>(),
            new FakePersonalCoachSettings(), clock, NullLogger<PersonalCoachWorker>.Instance);

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await clock.DelayScheduled.Task.WaitAsync(TestTimeout);
            worker.ExecuteTask!.IsCompleted.ShouldBeFalse();
            clock.Time.Advance(PersonalCoachWorker.Every);
            await nextPass.Task.WaitAsync(TestTimeout);
            attempts.ShouldBe(2);
            worker.ExecuteTask!.IsCompleted.ShouldBeFalse();
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None).WaitAsync(TestTimeout);
        }
    }

    [Fact]
    public async Task The_worker_passes_shutdown_cancellation_through_to_the_running_review()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var observedToken = CancellationToken.None;
        var attempts = 0;
        var coach = new SyntheticCoach(async cancellationToken =>
        {
            Interlocked.Increment(ref attempts);
            observedToken = cancellationToken;
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return false;
        });
        await using var services = new ServiceCollection().AddScoped<IPersonalCoach>(_ => coach).BuildServiceProvider();
        using var worker = new PersonalCoachWorker(services.GetRequiredService<IServiceScopeFactory>(),
            new FakePersonalCoachSettings(), new FakeTimeProvider(), NullLogger<PersonalCoachWorker>.Instance);

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await started.Task.WaitAsync(TestTimeout);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None).WaitAsync(TestTimeout);
        }

        observedToken.IsCancellationRequested.ShouldBeTrue();
        worker.ExecuteTask!.IsCanceled.ShouldBeTrue();
        attempts.ShouldBe(1);
    }

    private static TaskCanceledException RequestTimeout() =>
        new("Synthetic request timed out.", new TimeoutException("Synthetic HTTP timeout."));

    private sealed class SyntheticCoach(Func<CancellationToken, Task<bool>> run) : IPersonalCoach
    {
        public Task<bool> RunDueAsync(DateTimeOffset now, CancellationToken cancellationToken) => run(cancellationToken);
    }

    private sealed class WorkerClock : TimeProvider
    {
        public FakeTimeProvider Time { get; } = new();

        public TaskCompletionSource DelayScheduled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override DateTimeOffset GetUtcNow() => Time.GetUtcNow();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = Time.CreateTimer(callback, state, dueTime, period);
            DelayScheduled.TrySetResult();
            return timer;
        }
    }
}
