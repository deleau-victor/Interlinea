namespace Api.Jobs;

/// <summary>Read a results page (<c>Search</c>) or a booking panel (<c>Verify</c>).</summary>
internal enum JobKind { Search, Verify }

internal enum JobStatus { Queued, Claimed, Done, Abandoned }

/// <summary>
/// One request for the worker. <see cref="Payload"/> is a <c>PriceQueryDto</c> for a search, a
/// <c>SightingDto</c> for a verification, in jsonb.
/// </summary>
internal sealed class JobEntity
{
    public Guid Id { get; set; }
    public Guid SearchId { get; set; }
    public JobKind Kind { get; set; }
    public required string Payload { get; set; }

    /// <summary>The sighting a verification checks: kept to measure displayed against verified price.</summary>
    public Guid? SightingId { get; set; }

    public JobStatus Status { get; set; }

    /// <summary>The queue is served in this order: first queued, first served.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ClaimedUntil { get; set; }

    /// <summary>A queued job is not taken before then: set when it could not be measured.</summary>
    public DateTimeOffset? NotBefore { get; set; }

    /// <summary>When the last claim took the job: from there to <see cref="FinishedAt"/> is what a job costs.</summary>
    public DateTimeOffset? ClaimedAt { get; set; }

    /// <summary>When the job became done or abandoned.</summary>
    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary>
    /// The last claim of this job. A result answers one claim: posted twice, or after the job
    /// was claimed again, it is not applied a second time.
    /// </summary>
    public Guid? LeaseId { get; set; }

    /// <summary>"Could not measure" results so far; the job is abandoned past the configured limit.</summary>
    public int Attempts { get; set; }

    public string? FailureReason { get; set; }
}

/// <summary>A price displayed on a results page, as the worker read it. <see cref="Body"/> is a <c>SightingDto</c>.</summary>
internal sealed class SightingEntity
{
    public Guid Id { get; set; }
    public Guid JobId { get; set; }
    public Guid SearchId { get; set; }
    public required string Body { get; set; }
    public DateTimeOffset ObservedAt { get; set; }
}

/// <summary>A verified ticket, read on the booking panel of a sighting. <see cref="Body"/> is a <c>TicketDto</c>.</summary>
internal sealed class TicketEntity
{
    public Guid Id { get; set; }
    public Guid JobId { get; set; }
    public Guid SearchId { get; set; }
    public Guid SightingId { get; set; }
    public required string Body { get; set; }
    public DateTimeOffset ObservedAt { get; set; }
}
