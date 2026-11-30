using Api.CircuitBreaker;

namespace Api.Searches;

/// <summary>Jobs still to run, by kind: they do not cost the same.</summary>
internal readonly record struct JobsLeft(int Search, int Verify);

/// <summary>What a job of each kind has cost lately; <see langword="null"/> for a kind never measured.</summary>
internal sealed record JobDurations(TimeSpan? Search, TimeSpan? Verify);

/// <summary>When a search should be over, from the jobs left before it ends and what jobs cost lately.</summary>
internal static class Estimation
{
    /// <summary>
    /// Every job left, at the cost of its kind, from now or from the breaker's reopening. A kind
    /// never measured costs what the other costs: no booking panel is read before the first
    /// results pages are, and a search would otherwise have no estimate for its whole first phase.
    /// </summary>
    /// <returns>
    /// <see langword="null"/> with nothing measured yet, or while the session is dead: nothing
    /// says when a new profile will be provided.
    /// </returns>
    public static DateTimeOffset? CompletionAt(DateTimeOffset now, JobsLeft left, JobDurations measured, Halt? halt)
    {
        if (halt is { ResumesAt: null })
            return null;

        TimeSpan? search = measured.Search ?? measured.Verify;
        TimeSpan? verify = measured.Verify ?? measured.Search;
        if (search is not { } eachPage || verify is not { } eachPanel)
            return null;

        DateTimeOffset start = halt?.ResumesAt is { } reopens && reopens > now ? reopens : now;
        return start + (eachPage * left.Search) + (eachPanel * left.Verify);
    }
}
