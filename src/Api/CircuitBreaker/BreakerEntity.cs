namespace Api.CircuitBreaker;

/// <summary>
/// The single row of the circuit breaker. Kept in the base, never in the worker's memory: a
/// restarted pod would otherwise resume scraping in the middle of a detection.
/// </summary>
internal sealed class BreakerEntity
{
    public const int SingleRow = 1;

    public int Id { get; set; } = SingleRow;
    public DateTimeOffset? OpenedAt { get; set; }
    public DateTimeOffset? ReopensAt { get; set; }
}

internal enum WorkerSessionState { Alive, Expired }

/// <summary>The single row of the Google session state, as the worker last reported it.</summary>
internal sealed class WorkerSessionEntity
{
    public const int SingleRow = 1;

    public int Id { get; set; } = SingleRow;
    public WorkerSessionState State { get; set; }
    public DateTimeOffset ReportedAt { get; set; }
}
