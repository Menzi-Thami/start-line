namespace StartLine.Domain.Coaching;

/// <summary>A timed hard result the owner explicitly records; never inferred from a cached provider summary.</summary>
public enum PrivateBenchmarkKind { Benchmark, Race }

/// <summary>The measured block's elapsed time, not moving time or the whole warm-up/work/cool-down recording.</summary>
public sealed record PrivateBenchmarkResult(Guid Id, DateOnly Date, double DistanceKm, int ElapsedSeconds,
    int Effort, PrivateBenchmarkKind Kind);

/// <summary>The owner's own judgement about a linked recording. Measurements remain in the live source.</summary>
public sealed record PrivateRecordingFeedback(Guid ActivityId, bool HardEffort, int? Effort);

/// <summary>Ephemeral evidence adapter. A provider race label does not invent a runner-reported effort rating.</summary>
public sealed record PrivateOutlookObservation(Guid Id, DateOnly Date, double DistanceKm, int ElapsedSeconds,
    int? Effort, PrivateBenchmarkKind Kind, bool DeclaredRace = false, bool Detected = false)
{
    /// <summary>A time trial the plan asked for. Its time is the result, whatever the runner rated it.</summary>
    public bool Trial { get; init; }

    /// <summary>Pain, illness or cramps were reported that day, so it never supports faster training.</summary>
    public bool Hurt { get; init; }
}
