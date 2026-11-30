namespace Api.Searches;

/// <summary>Loads done against loads planned, for the current search.</summary>
internal sealed record ProgressDto(int Done, int Planned);

/// <summary>What <c>GET /searches/{id}</c> answers, to be asked again until <see cref="Status"/> is final.</summary>
internal sealed record SearchStatusDto(
    Guid Id,
    SearchStatus Status,
    SearchPhase Phase,
    ProgressDto Progress,
    DateTimeOffset? EstimatedCompletionAt,
    DateTimeOffset? ResumesAt,
    string? PauseReason);
