namespace Domain.Search.Planning.Partitions;

/// <summary>
/// What the worker measured on one side of a partition. Both floors are totals for that side
/// in both directions, so that the two pricing modes compare on the same scale.
/// </summary>
/// <param name="OneWaysFloor">
/// The cheapest one-way out on this side, added to the cheapest one-way back on the SAME side;
/// null when the side was not probed in that mode, or nothing was found in one of the two
/// directions.
/// </param>
/// <param name="RoundTripFloor">The lowest price measured for a RT; null if not measured or not found.</param>
/// <param name="Journeys">The distinct journeys observed on this side, both directions together.</param>
/// <param name="Days">The days the side was searched on, both directions together; never zero.</param>
/// <exception cref="ArgumentOutOfRangeException">A negative journey count, or no day at all.</exception>
public sealed record LegProfile(Money? OneWaysFloor, Money? RoundTripFloor, int Journeys, int Days)
{
    /// <summary>The distinct journeys observed, never negative.</summary>
    public int Journeys { get; } = Journeys >= 0
        ? Journeys
        : throw new ArgumentOutOfRangeException(nameof(Journeys), Journeys, "A journey count cannot be negative.");

    /// <summary>The days searched, at least one: a frequency over no day means nothing.</summary>
    public int Days { get; } = Days > 0
        ? Days
        : throw new ArgumentOutOfRangeException(nameof(Days), Days, "A side is searched on at least one day.");

    /// <summary>The average of distinct journeys per day, for display only: compare with <see cref="CompareFrequency"/>.</summary>
    public double FlightsPerDay => (double)Journeys / Days;

    /// <summary>
    /// Compares the frequency of this side with <paramref name="other"/>'s, exactly: on the
    /// counts, cross-multiplied, never on two rounded ratios. Two journeys over six days and one
    /// over three are the same frequency.
    /// </summary>
    /// <returns>Negative when this side has fewer flights a day, zero when as many, positive when more.</returns>
    public int CompareFrequency(LegProfile other) => ((long)Journeys * other.Days).CompareTo((long)other.Journeys * Days);

    /// <summary>
    /// Get the price floor for the requested paying mode
    /// </summary>
    /// <param name="pricing">The paying mode</param>
    /// <returns>The floor for the requested mode</returns>
    public Money? FloorFor(LegPricing pricing) => pricing == LegPricing.RoundTrip
        ? RoundTripFloor
        : OneWaysFloor;
}
