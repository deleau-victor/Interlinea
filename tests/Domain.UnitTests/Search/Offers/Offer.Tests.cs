using Domain.Search.Offers;
using Domain.Search.Offers.AncillaryCosts;
using Domain.Search.Offers.Warnings;
using Domain.Search.Planning.Partitions;
using Domain.Search.Ranking;

namespace Domain.UnitTests.Search.Offers;

public sealed class OfferTests
{
    private static readonly Partition Madrid = new(new AirportCode("MAD"), LegPricing.RoundTrip, LegPricing.RoundTrip);

    /// <summary>
    /// Two round-trip tickets self-connecting at Madrid, 600 and 300: the tickets, then the
    /// journeys in travel order on the way out and on the way back.
    /// </summary>
    private static (OfferedTicket[] Tickets, Journey[] Outbound, Journey[] Inbound) ViaMadridParts()
    {
        Journey toMadrid = Flights.Journey("CDG", "MAD", Flights.Outbound, duration: 2);
        Journey toLima = Flights.Journey("MAD", "LIM", Flights.Outbound.AddHours(5));
        Journey fromLima = Flights.Journey("LIM", "MAD", Flights.Inbound);
        Journey fromMadrid = Flights.Journey("MAD", "CDG", Flights.Inbound.AddHours(22), duration: 2);

        Ticket feeder = Flights.Ticket(600m, EUR, toMadrid, fromMadrid);
        Ticket longHaul = Flights.Ticket(300m, EUR, toLima, fromLima);

        return ([new OfferedTicket(feeder, []), new OfferedTicket(longHaul, [])], [toMadrid, toLima], [fromLima, fromMadrid]);
    }

    private static Offer ViaMadrid()
    {
        (OfferedTicket[] tickets, Journey[] outbound, Journey[] inbound) = ViaMadridParts();
        return new Offer(tickets, outbound, inbound, Madrid);
    }

    private static AncillaryCost Ancillary(AncillaryKind kind, string label, decimal amount, CurrencyCode? currency = null) =>
        new(kind, label, new Money(amount, currency ?? EUR), new Money(amount, currency ?? EUR));

    // —————————————————————— COMPUTED PROPERTIES TESTS ——————————————————————

    [Fact]
    public void TotalCost_WithoutAnyAncillaryCost_SumsEveryTicket()
    {
        // Arrange & Act
        Offer offer = ViaMadrid();

        // Assert
        offer.AncillaryCosts.Should().BeEmpty();
        offer.AncillaryTotal.Should().Be(new Money(0m, EUR));
        offer.TicketsPrice.Should().Be(new Money(900m, EUR));
        offer.TotalCost.Should().Be(new Money(900m, EUR));
    }

    [Fact]
    public void TotalCost_WithAncillaryCosts_SumsEveryTicketAndEveryAncillary()
    {
        // Arrange
        Offer offer = ViaMadrid() with
        {
            AncillaryCosts =
            [
                Ancillary(AncillaryKind.HotelNight, "Night at MAD", 80m),
                Ancillary(AncillaryKind.GroundTransfer, "CDG to ORY", 25m),
            ],
        };

        // Act & Assert
        offer.AncillaryTotal.Should().Be(new Money(105m, EUR));
        offer.TotalCost.Should().Be(new Money(1005m, EUR));
    }

    // —————————————————————— ANCILLARY COSTS AND WARNINGS TESTS ——————————————————————

    [Fact]
    public void AncillaryCosts_InAnotherCurrency_ThrowsArgumentException()
    {
        // Arrange & Act — refused when set, not when the total is first read.
        Func<Offer> offer = () => ViaMadrid() with
        {
            AncillaryCosts = [Ancillary(AncillaryKind.HotelNight, "Night at MAD", 80m, USD)],
        };

        // Assert
        offer.Should().ThrowExactly<ArgumentException>().Which.ParamName.Should().Be(nameof(Offer.AncillaryCosts));
    }

    [Fact]
    public void AncillaryCosts_AreCopied()
    {
        // Arrange
        List<AncillaryCost> costs = [Ancillary(AncillaryKind.HotelNight, "Night at MAD", 80m)];
        Offer offer = ViaMadrid() with { AncillaryCosts = costs };

        // Act — the list the offer was given changes afterwards.
        costs.Add(Ancillary(AncillaryKind.GroundTransfer, "CDG to ORY", 25m));

        // Assert
        offer.AncillaryTotal.Should().Be(new Money(80m, EUR));
    }

    [Fact]
    public void Warnings_AreCopied()
    {
        // Arrange
        List<OfferWarning> warnings = [new SelfTransferWarning(2)];
        Offer offer = ViaMadrid() with { Warnings = warnings };

        // Act
        warnings.Add(new AirportChangeWarning(new AirportCode("CDG"), new AirportCode("ORY")));

        // Assert
        offer.Warnings.Should().Equal(new SelfTransferWarning(2));
    }

    // —————————————————————— CONSTRUCTOR TESTS ——————————————————————

    [Fact]
    public void Constructor_WithoutAnyOutboundJourney_ThrowsArgumentException()
    {
        // Arrange
        (OfferedTicket[] tickets, _, Journey[] inbound) = ViaMadridParts();

        // Act
        Func<Offer> offer = () => new Offer(tickets, [], inbound, Madrid);

        // Assert
        offer.Should().ThrowExactly<ArgumentException>()
             .WithMessage("*outbound journey*")
             .Which.ParamName.Should().Be("outbound");
    }

    [Fact]
    public void Constructor_WithoutAnyInboundJourney_ThrowsArgumentException()
    {
        // Arrange
        (OfferedTicket[] tickets, Journey[] outbound, _) = ViaMadridParts();

        // Act
        Func<Offer> offer = () => new Offer(tickets, outbound, [], Madrid);

        // Assert
        offer.Should().ThrowExactly<ArgumentException>()
             .WithMessage("*inbound journey*")
             .Which.ParamName.Should().Be("inbound");
    }

    [Fact]
    public void Constructor_WithSeveralTicketsAndNoPartition_ThrowsArgumentException()
    {
        // Arrange — two tickets connecting in Madrid announced as a single ticket.
        (OfferedTicket[] tickets, Journey[] outbound, Journey[] inbound) = ViaMadridParts();

        // Act
        Func<Offer> offer = () => new Offer(tickets, outbound, inbound, via: null);

        // Assert
        offer.Should().ThrowExactly<ArgumentException>().Which.ParamName.Should().Be("via");
    }

    [Fact]
    public void Constructor_WithASingleTicketAndAPartition_ThrowsArgumentException()
    {
        // Arrange — a direct Paris⇄Lima round trip announced as going through Madrid.
        Journey toLima = Flights.Journey("CDG", "LIM", Flights.Outbound);
        Journey fromLima = Flights.Journey("LIM", "CDG", Flights.Inbound);
        OfferedTicket direct = new(Flights.Ticket(700m, EUR, toLima, fromLima), []);

        // Act
        Func<Offer> offer = () => new Offer([direct], [toLima], [fromLima], Madrid);

        // Assert
        offer.Should().ThrowExactly<ArgumentException>().Which.ParamName.Should().Be("via");
    }
}
