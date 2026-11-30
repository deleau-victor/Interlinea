namespace Api.CircuitBreaker;

/// <summary>The <c>CircuitBreaker</c> section.</summary>
internal sealed class BreakerOptions
{
    public const string Section = "CircuitBreaker";

    /// <summary>How long Google is left alone after it served its degraded regime.</summary>
    public TimeSpan Pause { get; set; }
}
