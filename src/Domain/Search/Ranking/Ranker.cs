using Domain.Search.Offers;
using Domain.Search.Planning;

namespace Domain.Search.Ranking;

/// <summary>
/// Rank the offers
/// </summary>
/// <param name="weights">The weights of each inconvenient</param>
public sealed class Ranker(RankingWeights weights)
{
    /// <summary>
    /// Rank the offer, from the better to the worst, at equal score, the lower price first
    /// </summary>
    /// <param name="offers">The offers to rank</param>
    /// <returns>The ranked offers</returns>
    public IReadOnlyList<RankedOffer> Rank(IEnumerable<Offer> offers) =>
        [.. offers
            .Select(offer => new RankedOffer(offer, Score(offer)))
            .OrderBy(ranked => ranked.Score)
            .ThenBy(ranked => ranked.Offer.TotalCost)
        ];

    /// <summary>
    /// Get the weighted score of an offer
    /// </summary>
    /// <param name="offer">The offer</param>
    /// <returns>The score of the offer</returns>
    /// <exception cref="InvalidOperationException">
    /// The offer is not in the currency of the weights: a configuration error, not a ranking outcome.
    /// </exception>
    public decimal Score(Offer offer) => offer.Currency != weights.Currency
        ? throw new InvalidOperationException(
            $"An offer in {offer.Currency} cannot be scored with weights in {weights.Currency}.")
        : offer.TotalCost.Amount
        + (weights.PerHour * (decimal)(offer.OutboundDuration + offer.InboundDuration).TotalHours)
        + (weights.PerStop * offer.Stops)
        + (weights.PerSelfTransfer * offer.SelfTransfers);

    /// <summary>Provisional score of a price Google displayed, before it is verified.</summary>
    /// <remarks>
    /// The offer formula, so that the sightings worth verifying are those most likely to end up
    /// on top: the price, plus every hour of the trip, plus every stop. No self-transfer term, a
    /// displayed price being one ticket. Ranking on the price alone would verify a 40-hour trip
    /// with three stops before a direct flight 50 euros dearer.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The price is not in the currency of the weights.</exception>
    public decimal Score(PriceSighting sighting) => sighting.Price.Currency != weights.Currency
        ? throw new InvalidOperationException(
            $"A price in {sighting.Price.Currency} cannot be scored with weights in {weights.Currency}.")
        : sighting.Price.Amount
        + (weights.PerHour * (decimal)sighting.Journeys.Sum(j => (j.ArrivalAt - j.DepartureAt).TotalHours))
        + (weights.PerStop * sighting.Journeys.Sum(j => j.Segments.Count - 1));

    /// <summary>Price sightings from the best to the worst provisional score; at equal score, the cheaper first.</summary>
    public IReadOnlyList<PriceSighting> RankSightings(IEnumerable<PriceSighting> sightings) =>
        [.. sightings
            .Select(sighting => (Sighting: sighting, Score: Score(sighting)))
            .OrderBy(ranked => ranked.Score)
            .ThenBy(ranked => ranked.Sighting.Price)
            .Select(ranked => ranked.Sighting)
        ];
}
