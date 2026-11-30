namespace Domain.Search.Ranking;

/// <summary>
/// The cost of each "inconvenient", given in the currency of the research.
/// This weights permit to compare on a valuable ladder
/// </summary>
/// <param name="PerDoubledDuration">
/// What a trip twice as long as the shortest one measured costs, in each direction: see
/// <see cref="ReferenceDurations"/>. At 150, fifteen hours for a Paris–Madrid whose direct takes
/// two cost 975; sixteen for a Paris–Lima whose direct takes thirteen cost 35.
/// </param>
/// <param name="PerStop">The cost of a layover beyond the first of the trip, which is free.</param>
/// <param name="PerSelfTransfer">The additional cost of a self-transfer layover</param>
/// <param name="Currency">
/// The currency the three costs are in: they are added to the price of an offer, so only to
/// an offer in this same currency.
/// </param>
/// <exception cref="ArgumentOutOfRangeException">
/// A weight is negative: it would reward the very inconvenience it prices, more stops ranking better.
/// </exception>
public sealed record RankingWeights(decimal PerDoubledDuration, decimal PerStop, decimal PerSelfTransfer, CurrencyCode Currency)
{
    /// <summary>The cost of a trip twice as long as the shortest measured, never negative.</summary>
    public decimal PerDoubledDuration { get; } = NotNegative(PerDoubledDuration, nameof(PerDoubledDuration));

    /// <summary>The cost of a layover beyond the first, never negative.</summary>
    public decimal PerStop { get; } = NotNegative(PerStop, nameof(PerStop));

    /// <summary>The additional cost of a self-transfer layover, never negative.</summary>
    public decimal PerSelfTransfer { get; } = NotNegative(PerSelfTransfer, nameof(PerSelfTransfer));

    private static decimal NotNegative(decimal weight, string name) =>
        weight >= 0m ? weight : throw new ArgumentOutOfRangeException(name, weight, "A ranking weight cannot be negative.");
}
