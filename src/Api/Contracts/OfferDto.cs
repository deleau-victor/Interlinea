using Domain.Fares;
using Domain.Search.Offers;
using Domain.Search.Offers.AncillaryCosts;
using Domain.Search.Ranking;

namespace Api.Contracts;

/// <summary>Another seller of the same flights, dearer than the one selected.</summary>
internal sealed record AlternativeDto(string Seller, SellerKind SellerKind, MoneyDto Price, bool CheckedBagIncluded, Uri? BookingLink)
{
    public static AlternativeDto Of(Ticket ticket) =>
        new(ticket.Seller.Name, ticket.Seller.Kind, MoneyDto.Of(ticket.Price), ticket.CheckedBagIncluded, ticket.BookingLink);
}

/// <summary>A ticket to buy, from its cheapest seller once the estimated bag is counted, with the others.</summary>
internal sealed record OfferedTicketDto(
    string Seller,
    SellerKind SellerKind,
    MoneyDto Price,
    bool CheckedBagIncluded,
    Uri? BookingLink,
    IReadOnlyList<JourneyDto> Journeys,
    IReadOnlyList<AlternativeDto> Alternatives)
{
    public static OfferedTicketDto Of(OfferedTicket offered) =>
        new(offered.Selected.Seller.Name, offered.Selected.Seller.Kind, MoneyDto.Of(offered.Selected.Price),
            offered.Selected.CheckedBagIncluded, offered.Selected.BookingLink,
            [.. offered.Selected.Journeys.Select(JourneyDto.Of)], [.. offered.Alternatives.Select(AlternativeDto.Of)]);
}

internal sealed record AncillaryCostDto(AncillaryKind Kind, string Label, MoneyDto Amount);

/// <summary>
/// A ranked offer, as <c>GET /searches/{id}</c> shows it: the lower the score, the better.
/// Written once, when the search completes; read back as is.
/// </summary>
internal sealed record OfferDto(
    int Rank,
    decimal Score,
    MoneyDto TotalCost,
    MoneyDto TicketsPrice,
    IReadOnlyList<OfferedTicketDto> Tickets,
    IReadOnlyList<AncillaryCostDto> AncillaryCosts,
    TimeSpan OutboundDuration,
    TimeSpan InboundDuration,
    int Stops,
    int SelfTransfers,
    IReadOnlyList<string> Warnings)
{
    public static OfferDto Of(int rank, RankedOffer ranked)
    {
        Offer offer = ranked.Offer;
        return new(rank, ranked.Score, MoneyDto.Of(offer.TotalCost), MoneyDto.Of(offer.TicketsPrice),
            [.. offer.Tickets.Select(OfferedTicketDto.Of)],
            [.. offer.AncillaryCosts.Select(cost => new AncillaryCostDto(cost.Kind, cost.Label, MoneyDto.Of(cost.Amount)))],
            offer.OutboundDuration, offer.InboundDuration, offer.Stops, offer.SelfTransfers,
            [.. offer.Warnings.Select(warning => warning.ToString())]);
    }
}
