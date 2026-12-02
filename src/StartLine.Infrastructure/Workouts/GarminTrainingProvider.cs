using Microsoft.Extensions.Options;
using StartLine.Application.Features.Workouts;
using StartLine.Domain.Plans;

namespace StartLine.Infrastructure.Workouts;

/// <summary>
/// Settings for Garmin's Training API. <c>Garmin:TrainingApi:Enabled</c> is off by default everywhere. Turning it on does
/// not make sending live: there is no adapter until Garmin approves Taperday and its own documentation is in hand.
/// </summary>
public sealed class GarminOptions
{
    public const string Section = "Garmin:TrainingApi";

    public bool Enabled { get; set; }
}

/// <summary>Always off for now, with the reason. Never pretends a workout was sent.</summary>
internal sealed class GarminTrainingProvider(IOptions<GarminOptions> options) : IGarminTrainingProvider
{
    public const string NotApprovedReason = "Sending to Garmin isn't available yet. Download the .FIT file and copy it to your watch instead.";

    public GarminAvailability Availability => new(false, options.Value.Enabled
        ? NotApprovedReason + " (Garmin access is switched on in settings, but no approved Training API connection exists.)"
        : NotApprovedReason);

    public Task<GarminPublishResult> PublishAsync(Guid runnerId, StructuredWorkout workout, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Garmin publishing is not available: there is no approved Training API connection.");
}
