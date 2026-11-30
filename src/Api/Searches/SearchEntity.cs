namespace Api.Searches;

internal enum SearchStatus { Queued, Running, Paused, Completed, Failed }

internal enum SearchPhase { Search, Verify }

/// <summary>A search as the base keeps it. <see cref="Criteria"/> is a <c>SearchCriteriaDto</c> in jsonb.</summary>
internal sealed class SearchEntity
{
    public Guid Id { get; set; }
    public required string Criteria { get; set; }
    public SearchStatus Status { get; set; }
    public SearchPhase Phase { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>Why the search is paused, when it is: <c>degraded</c> or <c>session_expired</c>.</summary>
    public string? PauseReason { get; set; }
}

/// <summary>A ranked offer of a completed search; <see cref="Body"/> is its JSON.</summary>
internal sealed class OfferEntity
{
    public Guid Id { get; set; }
    public Guid SearchId { get; set; }
    public int Rank { get; set; }
    public decimal Score { get; set; }
    public required string Body { get; set; }
}
