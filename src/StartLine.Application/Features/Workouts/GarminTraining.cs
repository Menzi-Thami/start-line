using StartLine.Application.Common.Dispatcher;
using StartLine.Domain.Plans;

namespace StartLine.Application.Features.Workouts;

/// <summary>Whether workouts can be sent to Garmin Connect, and if not, the plain reason.</summary>
public sealed record GarminAvailability(bool Live, string Reason);

/// <summary>
/// The seam for Garmin's official Training API (publish a workout to the runner's Garmin Connect calendar, which then
/// syncs to the watch). It exists so the rest of Taperday can be built and tested against it, but no live adapter is
/// written yet: Taperday has no approved Garmin developer access, credentials or Training API documentation to build
/// one from, and endpoints, scopes and payloads must not be guessed. Until then <see cref="Availability"/> says why it's off.
/// </summary>
public interface IGarminTrainingProvider
{
    GarminAvailability Availability { get; }

    /// <summary>Publishes one workout for a date. Only called when <see cref="Availability"/> is live.</summary>
    Task<GarminPublishResult> PublishAsync(Guid runnerId, StructuredWorkout workout, CancellationToken cancellationToken);
}

/// <summary>What Garmin Connect said. Published means it's on the Connect calendar, not that a watch has it.</summary>
public sealed record GarminPublishResult(GarminPublishStatus Status, string? ExternalWorkoutId = null, string? FailureCode = null);

public enum GarminPublishStatus
{
    Published,
    RetryLater,
    ReconnectRequired,
    Failed,
}

/// <summary>What the app can offer for getting a workout onto a watch.</summary>
public sealed record WorkoutDeliveryDto(bool FileDownload, bool GarminLive, string GarminReason);

public sealed record GetWorkoutDeliveryQuery : IRequest<WorkoutDeliveryDto>;

internal sealed class GetWorkoutDeliveryHandler(IGarminTrainingProvider garmin) : IRequestHandler<GetWorkoutDeliveryQuery, WorkoutDeliveryDto>
{
    public Task<WorkoutDeliveryDto> Handle(GetWorkoutDeliveryQuery request, CancellationToken cancellationToken)
    {
        var availability = garmin.Availability;
        return Task.FromResult(new WorkoutDeliveryDto(true, availability.Live, availability.Reason));
    }
}
