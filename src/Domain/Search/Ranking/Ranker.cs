using Domain.Fares;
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
    /// <param name="measured">
    /// The shortest trips measured on the search beyond these offers. Only the best sightings get
    /// verified: the direct may be missing from the offers, and still be the yardstick.
    /// </param>
    /// <returns>The ranked offers</returns>
    public IReadOnlyList<RankedOffer> Rank(IEnumerable<Offer> offers, ReferenceDurations? measured = null)
    {
        List<Offer> candidates = [.. offers];
        if (candidates.Count == 0)
            return [];

        ReferenceDurations reference = new ReferenceDurations(
                candidates.Min(offer => offer.OutboundDuration), candidates.Min(offer => offer.InboundDuration))
            .ShortestWith(measured);
        return [.. candidates
            .Select(offer => new RankedOffer(offer, Score(offer, reference)))
            .OrderBy(ranked => ranked.Score)
            .ThenBy(ranked => ranked.Offer.TotalCost)
        ];
    }

    /// <summary>
    /// Get the weighted score of an offer
    /// </summary>
    /// <param name="offer">The offer</param>
    /// <param name="reference">The shortest trip measured in each direction of the search.</param>
    /// <returns>The score of the offer</returns>
    /// <exception cref="InvalidOperationException">
    /// The offer is not in the currency of the weights: a configuration error, not a ranking outcome.
    /// </exception>
    /// <exception cref="ArgumentException">The offer is faster than the reference, which is then not the shortest.</exception>
    public decimal Score(Offer offer, ReferenceDurations reference) => offer.Currency != weights.Currency
        ? throw new InvalidOperationException(
            $"An offer in {offer.Currency} cannot be scored with weights in {weights.Currency}.")
        : offer.TotalCost.Amount
        + Slowness(offer.OutboundDuration, reference.Outbound)
        + Slowness(offer.InboundDuration, InboundOf(reference))
        + Layovers(offer.Stops)
        + (weights.PerSelfTransfer * offer.SelfTransfers);

    /// <summary>Provisional score of a price Google displayed, before it is verified.</summary>
    /// <remarks>
    /// The offer formula, so that the sightings worth verifying are those most likely to end up
    /// on top: the price, plus how much slower than the shortest each way is, plus the stops. No
    /// self-transfer term, a displayed price being one ticket. Ranking on the price alone would
    /// verify a 40-hour trip with three stops before a direct flight 50 euros dearer.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The price is not in the currency of the weights.</exception>
    /// <exception cref="ArgumentException">A journey is faster than the reference, which is then not the shortest.</exception>
    public decimal Score(PriceSighting sighting, ReferenceDurations reference) => sighting.Price.Currency != weights.Currency
        ? throw new InvalidOperationException(
            $"A price in {sighting.Price.Currency} cannot be scored with weights in {weights.Currency}.")
        : sighting.Price.Amount
        + Slowness(DurationOf(sighting.FirstJourney), reference.Outbound)
        + (sighting.ReturnJourney is { } back ? Slowness(DurationOf(back), InboundOf(reference)) : 0m)
        + Layovers(sighting.Journeys.Sum(j => j.Segments.Count - 1));

    /// <summary>Price sightings from the best to the worst provisional score; at equal score, the cheaper first.</summary>
    public IReadOnlyList<PriceSighting> RankSightings(IEnumerable<PriceSighting> sightings)
    {
        List<PriceSighting> candidates = [.. sightings];
        if (Measure(candidates) is not { } reference)
            return [];

        return [.. candidates
            .Select(sighting => (Sighting: sighting, Score: Score(sighting, reference)))
            .OrderBy(ranked => ranked.Score)
            .ThenBy(ranked => ranked.Sighting.Price)
            .Select(ranked => ranked.Sighting)
        ];
    }

    /// <summary>
    /// The shortest way out and the shortest way back among the sightings, each taken from
    /// whichever sighting has it; <see langword="null"/> when there is none.
    /// </summary>
    /// <remarks>The sightings answer one search: their first journey is the way out, their second the way back.</remarks>
    public static ReferenceDurations? Measure(IEnumerable<PriceSighting> sightings)
    {
        List<PriceSighting> measured = [.. sightings];
        if (measured.Count == 0)
            return null;

        TimeSpan[] back = [.. measured.Where(s => s.ReturnJourney is not null).Select(s => DurationOf(s.ReturnJourney!))];
        return new ReferenceDurations(measured.Min(s => DurationOf(s.FirstJourney)), back.Length == 0 ? null : back.Min());
    }

    private static TimeSpan DurationOf(Journey journey) => journey.ArrivalAt - journey.DepartureAt;

    private static TimeSpan InboundOf(ReferenceDurations reference) =>
        reference.Inbound ?? throw new ArgumentException("No way back was measured to weigh this one against.", nameof(reference));

    /// <summary>
    /// The weight times how much longer than the reference the trip is: nothing at the reference,
    /// the whole weight at twice it. Multiplied before it is divided, so that 16 hours against 12
    /// give exactly a third.
    /// </summary>
    private decimal Slowness(TimeSpan duration, TimeSpan reference) => duration < reference
        ? throw new ArgumentException(
            $"A trip of {duration} cannot be faster than the shortest measured, {reference}.", nameof(reference))
        : weights.PerDoubledDuration * (duration - reference).Ticks / reference.Ticks;

    /// <summary>Every stop of the trip but the first, in either direction.</summary>
    private decimal Layovers(int stops) => weights.PerStop * Math.Max(0, stops - 1);
}
