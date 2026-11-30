namespace Api.CircuitBreaker;

/// <summary>Why the worker must take nothing now, and until when.</summary>
/// <param name="Reason"><see cref="Degraded"/> or <see cref="SessionExpired"/>.</param>
/// <param name="ResumesAt">When it takes again by itself; <see langword="null"/> when it waits on a hand: a new Google profile.</param>
internal sealed record Halt(string Reason, DateTimeOffset? ResumesAt)
{
    /// <summary>Google served its degraded regime: everything waits for the breaker to reopen.</summary>
    public const string Degraded = "degraded";

    /// <summary>The worker's Google session is dead: nothing resumes before a new profile is provided.</summary>
    public const string SessionExpired = "session_expired";
}
