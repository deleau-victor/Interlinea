using Domain.Fares;
using Domain.Reference.Airports;

namespace Api.Contracts;

/// <summary>A price read on a booking panel: one seller, verified, with the link to book it.</summary>
internal sealed record TicketDto(
    IReadOnlyList<JourneyDto> Journeys,
    MoneyDto Price,
    string Seller,
    SellerKind SellerKind,
    bool CheckedBagIncluded,
    DateTimeOffset ObservedAt,
    Uri? BookingLink)
{
    /// <param name="id">The identity the Api gives the ticket: the worker does not name it.</param>
    /// <inheritdoc cref="SegmentDto.ToDomain"/>
    public Ticket ToDomain(Guid id, AirportCatalog airports) =>
        new Ticket(id,
            [.. ContractJson.Required(Journeys, nameof(Journeys)).Select(journey => journey.ToDomain(airports))],
            ContractJson.Required(Price, nameof(Price)).ToDomain(),
            new Seller(ContractJson.Required(Seller, nameof(Seller)), SellerKind),
            CheckedBagIncluded,
            ObservedAt)
        {
            BookingLink = BookingLink,
        };

    public static TicketDto Of(Ticket ticket) =>
        new([.. ticket.Journeys.Select(JourneyDto.Of)], MoneyDto.Of(ticket.Price),
            ticket.Seller.Name, ticket.Seller.Kind, ticket.CheckedBagIncluded, ticket.ObservedAt, ticket.BookingLink);
}
