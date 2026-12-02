using Api.CircuitBreaker;
using Api.Contracts;

namespace Api.Jobs;

/// <summary>
/// The version of the messages between the Api and the worker. Every message carries it, so
/// that a worker left on an older image is refused before it takes a job, not after.
/// </summary>
internal static class WorkerContract
{
    public const int Version = 1;
}

internal sealed record ClaimRequest(int Contract);

/// <summary>
/// A job handed to the worker: <see cref="Query"/> for a search, <see cref="Sighting"/> for a
/// verification, with the query of the page the sighting was read on. <see cref="LeaseId"/> names this claim and no other: a result must bring it
/// back, so that a late or repeated answer cannot be applied twice.
/// </summary>
/// <param name="Currency">The currency the worker must read prices in: the search's own.</param>
internal sealed record ClaimedJobDto(
    int Contract, Guid JobId, Guid LeaseId, JobKind Kind, string Currency, PriceQueryDto? Query, SightingDto? Sighting);

/// <param name="AverageLoadSeconds">How long one page load has taken so far, measured by the worker.</param>
internal sealed record ProgressRequest(int Contract, Guid LeaseId, int LoadsDone, double AverageLoadSeconds);

/// <summary>What the worker made of a job. The three never mean the same thing.</summary>
internal enum ResultStatus
{
    /// <summary>Read. An empty list means Google has no flight: an answer, not a failure.</summary>
    Done,

    /// <summary>Could not measure (page not loaded, layout unreadable): retried, up to a limit.</summary>
    Failed,

    /// <summary>Google served its degraded regime: the job goes back to the queue, untouched.</summary>
    Degraded,
}

/// <summary>
/// The result of a claimed job: <see cref="Sightings"/> for a search, <see cref="Tickets"/> for a
/// verification, both only when <see cref="Status"/> is <see cref="ResultStatus.Done"/>.
/// </summary>
/// <param name="Reason">Why the job could not be measured; required when it failed.</param>
internal sealed record ResultRequest(
    int Contract,
    Guid LeaseId,
    ResultStatus Status,
    string? Reason = null,
    IReadOnlyList<SightingDto>? Sightings = null,
    IReadOnlyList<TicketDto>? Tickets = null);

internal sealed record SessionRequest(int Contract, WorkerSessionState State);
