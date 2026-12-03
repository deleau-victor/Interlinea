namespace Api.Jobs;

/// <summary>The pace of the queue, from the <c>Jobs</c> section of the configuration.</summary>
internal sealed class JobOptions
{
    public const string Section = "Jobs";

    /// <summary>How long a claim holds its job without news; every progress report renews it.</summary>
    public TimeSpan LeaseDuration { get; set; }

    /// <summary>How long a claim waits on an empty queue before answering that there is nothing.</summary>
    public TimeSpan ClaimWait { get; set; }

    /// <summary>"Could not measure" results a job may give before it is abandoned.</summary>
    public int MaxAttempts { get; set; }

    /// <summary>
    /// How long a job that could not be measured waits before it is taken again. Taken at once,
    /// the same page is loaded twice within a second: measured on 2026-12-03, the second load got
    /// Google's captcha, twice.
    /// </summary>
    public TimeSpan RetryDelay { get; set; }

    /// <summary>
    /// The least time between two claims, whatever the jobs: one worker loads Google at most once
    /// in it. Measured on 2026-12-03: six jobs of one search claimed and loaded within two seconds,
    /// each failing at once; the retry delay holds one job back, never the others.
    /// </summary>
    public TimeSpan MinClaimInterval { get; set; }

    public bool IsValid => LeaseDuration > TimeSpan.Zero && ClaimWait >= TimeSpan.Zero && MaxAttempts >= 1
        && RetryDelay >= TimeSpan.Zero && MinClaimInterval >= TimeSpan.Zero;
}
