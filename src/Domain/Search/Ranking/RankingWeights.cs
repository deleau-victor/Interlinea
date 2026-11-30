namespace Domain.Search.Ranking;

/// <summary>
/// The cost of each "inconvenient", given in the currency of the research.
/// This weights permit to compare on a valuable ladder
/// </summary>
/// <param name="PerHour">The cost for an hour of trip</param>
/// <param name="PerStop">The cost of a layover</param>
/// <param name="PerSelfTransfer">The additional cost of a self-transfer layover</param>
/// <param name="Currency">
/// The currency the three costs are in: they are added to the price of an offer, so only to
/// an offer in this same currency.
/// </param>
/// <exception cref="ArgumentOutOfRangeException">
/// A weight is negative: it would reward the very inconvenience it prices, more stops ranking better.
/// </exception>
public sealed record RankingWeights(decimal PerHour, decimal PerStop, decimal PerSelfTransfer, CurrencyCode Currency)
{
    /// <summary>The cost for an hour of trip, never negative.</summary>
    public decimal PerHour { get; } = NotNegative(PerHour, nameof(PerHour));

    /// <summary>The cost of a layover, never negative.</summary>
    public decimal PerStop { get; } = NotNegative(PerStop, nameof(PerStop));

    /// <summary>The additional cost of a self-transfer layover, never negative.</summary>
    public decimal PerSelfTransfer { get; } = NotNegative(PerSelfTransfer, nameof(PerSelfTransfer));

    private static decimal NotNegative(decimal weight, string name) =>
        weight >= 0m ? weight : throw new ArgumentOutOfRangeException(name, weight, "A ranking weight cannot be negative.");
}
