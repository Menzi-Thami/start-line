namespace StartLine.Domain.Coaching;

/// <summary>A timed hard result the owner explicitly records; never inferred from a cached provider summary.</summary>
public enum PrivateBenchmarkKind { Benchmark, Race }

/// <summary>The measured block's elapsed time, not moving time or the whole warm-up/work/cool-down recording.</summary>
public sealed record PrivateBenchmarkResult(Guid Id, DateOnly Date, double DistanceKm, int ElapsedSeconds,
    int Effort, PrivateBenchmarkKind Kind);
