namespace Domain.Search.Ranking;

/// <summary>
/// The shortest trip measured in each direction of a search: the yardstick every other trip
/// time is weighed against.
/// </summary>
/// <remarks>
/// An extra hour does not weigh the same on every route. Fifteen hours for a Paris–Madrid whose
/// fastest trip takes two is an aberration; sixteen for a Paris–Lima whose fastest takes thirteen
/// is a stop like any other. A trip is therefore judged by how much longer it is than the
/// shortest one measured on the same search, the direct flight whenever Google showed one.
/// Being the shortest known, the reference is never longer than a trip it measures.
/// </remarks>
public sealed record ReferenceDurations
{
    /// <param name="outbound">The shortest way out.</param>
    /// <param name="inbound">The shortest way back; <see langword="null"/> when only one-ways were measured.</param>
    /// <exception cref="ArgumentOutOfRangeException">A duration is not positive: no trip is shorter than nothing.</exception>
    public ReferenceDurations(TimeSpan outbound, TimeSpan? inbound)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(outbound, TimeSpan.Zero);
        if (inbound is { } back)
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(back, TimeSpan.Zero, nameof(inbound));
        (Outbound, Inbound) = (outbound, inbound);
    }

    public TimeSpan Outbound { get; }

    public TimeSpan? Inbound { get; }

    /// <summary>
    /// The shorter of the two in each direction: what is measured elsewhere on the search, such
    /// as a direct that was not verified, still counts.
    /// </summary>
    public ReferenceDurations ShortestWith(ReferenceDurations? other) =>
        other is null
            ? this
            : new(Shortest(Outbound, other.Outbound),
                Inbound is { } mine && other.Inbound is { } theirs ? Shortest(mine, theirs) : Inbound ?? other.Inbound);

    private static TimeSpan Shortest(TimeSpan left, TimeSpan right) => left <= right ? left : right;
}
