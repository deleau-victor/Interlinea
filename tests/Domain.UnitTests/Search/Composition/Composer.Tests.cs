using Domain.Search;
using Domain.Search.Composition;
using Domain.Search.Offers;
using Domain.Search.Offers.AncillaryCosts;
using Domain.Search.Offers.Warnings;
using Domain.Search.Planning.Partitions;
using Domain.TravelRules;

namespace Domain.UnitTests.Search.Composition;

/// <remarks>
/// Every date here is in December 2026. The 1st is a Tuesday, the 2nd a Wednesday, the 3rd a
/// Thursday; the 20th is a Sunday, the 21st a Monday, the 22nd a Tuesday, the 23rd a Wednesday.
/// With nineteen nights and a departure between the 1st and the 3rd, the request asks for
/// (1st→20th), (2nd→21st) and (3rd→22nd), and its envelopes are 1st-3rd and 20th-22nd.
/// </remarks>
public sealed class ComposerTests
{
    private static readonly Composer Composer = new(Flights.Airports, Flights.Policy, new ExchangeRates([]));

    private static DateOnly December(int day) => new(2026, 12, day);

    private static DateTimeOffset At(int day, int hour) => new(2026, 12, day, hour, 0, 0, TimeSpan.Zero);

    private static SearchRequest Request(
        IEnumerable<int>? nights = null,
        IEnumerable<DayOfWeek>? returnDays = null,
        IEnumerable<AirportCode>? origins = null,
        BaggageOption baggage = BaggageOption.CabinOnly,
        ReturnAirportOption returnAirport = ReturnAirportOption.SameCity) => new(
        origins ?? [new AirportCode("CDG")],
        new AirportCode("LIM"),
        new DateRange(December(1), December(3)),
        nights ?? [19],
        Enum.GetValues<DayOfWeek>(),
        returnDays ?? Enum.GetValues<DayOfWeek>(),
        baggage,
        "EUR",
        Flights.ObservedAt,
        returnAirport);

    /// <summary>A round trip to Lima bought as one ticket.</summary>
    private static Ticket RoundTrip(int departureDay, int returnDay, string backTo = "CDG") => Flights.Ticket(
        700m, "EUR",
        Flights.Journey("CDG", "LIM", At(departureDay, 10)),
        Flights.Journey("LIM", backTo, At(returnDay, 10)));

    private static IReadOnlyList<Offer> SingleTickets(SearchRequest request, params Ticket[] tickets) =>
        Composer.Compose(request, tickets, []);

    // —————————————————————— SINGLE TICKET TESTS ——————————————————————

    [Fact]
    public void SingleTicket_ForARequestedTrip_IsOffered()
    {
        // Arrange — nineteen nights from the 1st: the first candidate of the request.
        Ticket ticket = RoundTrip(1, 20);

        // Act
        IReadOnlyList<Offer> offers = SingleTickets(Request(), ticket);

        // Assert
        offers.Should().ContainSingle().Which.Tickets.Should().ContainSingle()
            .Which.Selected.Should().BeSameAs(ticket);
    }

    [Fact]
    public void SingleTicket_WithAStayLengthNotRequested_IsNotOffered()
    {
        // Arrange — the 3rd and the 20th each sit inside their envelope, but seventeen nights
        // were never asked for. Only the stay length refuses this ticket.
        Ticket ticket = RoundTrip(3, 20);

        // Act
        IReadOnlyList<Offer> offers = SingleTickets(Request(), ticket);

        // Assert
        offers.Should().BeEmpty();
    }

    [Fact]
    public void SingleTicket_ReturningOnARefusedWeekday_IsNotOffered()
    {
        // Arrange — nineteen or twenty nights, back on a Monday or a Wednesday: the candidates
        // are (1st→21st), (2nd→21st) and (3rd→23rd), the return envelope 21st-23rd. Leaving on
        // the 2nd and coming back on the 22nd is twenty nights, an accepted stay, and both dates
        // sit inside their envelopes: only the 22nd being a TUESDAY refuses it.
        SearchRequest request = Request(nights: [19, 20], returnDays: [DayOfWeek.Monday, DayOfWeek.Wednesday]);
        Ticket ticket = RoundTrip(2, 22);

        // Act
        IReadOnlyList<Offer> offers = SingleTickets(request, ticket);

        // Assert
        offers.Should().BeEmpty();
    }

    [Fact]
    public void SingleTicket_DatedByLocalTimes_IsOffered()
    {
        // Arrange — Paris on the 1st at 10:00, back from Lima on the 20th at 23:30 Lima time:
        // nineteen nights, as asked. In UTC the return leaves on the 21st, twenty nights.
        Ticket ticket = Flights.Ticket(700m, "EUR",
            Flights.Journey("CDG", "LIM", Flights.At("CDG", 1, 10), Flights.At("LIM", 1, 16)),
            Flights.Journey("LIM", "CDG", Flights.At("LIM", 20, 23, 30), Flights.At("CDG", 21, 17, 30)));

        // Act
        IReadOnlyList<Offer> offers = SingleTickets(Request(), ticket);

        // Assert
        offers.Should().ContainSingle().Which.Tickets.Should().ContainSingle()
            .Which.Selected.Should().BeSameAs(ticket);
    }

    // —————————————————————— RETURN CITY TESTS ——————————————————————

    /// <summary>
    /// Montreal is one of the accepted origins on purpose: a rule that only asks for the
    /// return to land on SOME origin accepts Montreal and refuses Orly, the exact opposite of
    /// the rule wanted.
    /// </summary>
    private static SearchRequest FromParisOrMontreal() =>
        Request(origins: [new AirportCode("CDG"), new AirportCode("YUL")]);

    [Fact]
    public void SingleTicket_ReturningToAnotherCity_IsNotOffered()
    {
        // Arrange — left from Paris, back to Montreal.
        Ticket ticket = RoundTrip(1, 20, backTo: "YUL");

        // Act
        IReadOnlyList<Offer> offers = SingleTickets(FromParisOrMontreal(), ticket);

        // Assert
        offers.Should().BeEmpty();
    }

    [Fact]
    public void SingleTicket_ReturningToAnotherAirportOfTheSameCity_IsOffered()
    {
        // Arrange — left from Roissy, back to Orly: Orly is not an accepted origin, but it is Paris.
        Ticket ticket = RoundTrip(1, 20, backTo: "ORY");

        // Act
        IReadOnlyList<Offer> offers = SingleTickets(FromParisOrMontreal(), ticket);

        // Assert
        offers.Should().ContainSingle().Which.Tickets.Should().ContainSingle()
            .Which.Selected.Should().BeSameAs(ticket);
    }

    [Fact]
    public void SingleTicket_ReturningToAnotherAirportOfTheSameCity_IsNotOfferedWhenTheExactAirportIsRequired()
    {
        // Arrange — left from Roissy, back to Orly, the traveller's car parked at Roissy.
        Ticket ticket = RoundTrip(1, 20, backTo: "ORY");

        // Act
        IReadOnlyList<Offer> offers = SingleTickets(Request(returnAirport: ReturnAirportOption.SameAirport), ticket);

        // Assert
        offers.Should().BeEmpty();
    }

    [Fact]
    public void SingleTicket_ReturningToTheAirportLeftFrom_IsOfferedWhenTheExactAirportIsRequired()
    {
        // Arrange — back to Roissy: the exact airport refuses Orly, not every return.
        Ticket ticket = RoundTrip(1, 20, backTo: "CDG");

        // Act
        IReadOnlyList<Offer> offers = SingleTickets(Request(returnAirport: ReturnAirportOption.SameAirport), ticket);

        // Assert
        offers.Should().ContainSingle().Which.Tickets.Should().ContainSingle()
            .Which.Selected.Should().BeSameAs(ticket);
    }

    [Fact]
    public void SingleTicket_ReturningToAnAirportMissingFromTheCatalog_IsNotOfferedAndDoesNotThrow()
    {
        // Arrange — Brussels is not in the catalog. One unknown airport sent by the worker must
        // cost one ticket, not the whole search.
        Ticket ticket = RoundTrip(1, 20, backTo: "BRU");

        // Act
        IReadOnlyList<Offer> offers = SingleTickets(Request(), ticket);

        // Assert
        offers.Should().BeEmpty();
    }

    [Fact]
    public void SingleTicket_ReturningToTheSameAirportMissingFromTheCatalog_IsOffered()
    {
        // Arrange — Brussels is not in the catalog, but there and back from Brussels needs no
        // catalog to be a trip home.
        SearchRequest request = Request(origins: [new AirportCode("BRU")]);
        Ticket ticket = Flights.Ticket(700m, "EUR",
            Flights.Journey("BRU", "LIM", At(1, 10)),
            Flights.Journey("LIM", "BRU", At(20, 10)));

        // Act
        IReadOnlyList<Offer> offers = SingleTickets(request, ticket);

        // Assert
        offers.Should().ContainSingle().Which.Tickets.Should().ContainSingle()
            .Which.Selected.Should().BeSameAs(ticket);
    }

    // —————————————————————— PARTITION TESTS ——————————————————————

    /// <summary>
    /// One-ways between Paris and Madrid, a Madrid⇄Lima round trip as the anchor. The anchor
    /// leaves Lima on the 20th at 02:00 and lands in Madrid at 14:00, so a departure from Paris
    /// on the 1st is nineteen nights and one on the 3rd is seventeen.
    /// </summary>
    private static (IReadOnlyList<Offer> Offers, Ticket[] Tickets) ViaMadrid(int departureDay) =>
        ViaMadrid(At(departureDay, 8), At(departureDay, 12), At(20, 18));

    private static (IReadOnlyList<Offer> Offers, Ticket[] Tickets) ViaMadrid(
        DateTimeOffset toMadridAt, DateTimeOffset toLimaAt, DateTimeOffset fromMadridAt)
    {
        Ticket toMadrid = Flights.Ticket(80m, "EUR", Flights.Journey("CDG", "MAD", toMadridAt, duration: 2));
        Ticket longHaul = Flights.Ticket(500m, "EUR",
            Flights.Journey("MAD", "LIM", toLimaAt),
            Flights.Journey("LIM", "MAD", At(20, 2)));
        Ticket fromMadrid = Flights.Ticket(90m, "EUR", Flights.Journey("MAD", "CDG", fromMadridAt, duration: 2));

        var plan = new PartitionPlan(
            new Partition(new AirportCode("MAD"), LegPricing.OneWays, LegPricing.RoundTrip),
            TripSide.Destination);

        return (Composer.Compose(Request(), [toMadrid, longHaul, fromMadrid], [plan]), [toMadrid, longHaul, fromMadrid]);
    }

    [Fact]
    public void ViaPartition_ForARequestedTrip_IsOffered()
    {
        // Arrange & Act
        (IReadOnlyList<Offer> offers, Ticket[] tickets) = ViaMadrid(departureDay: 1);

        // Assert
        offers.Should().ContainSingle().Which.Tickets.Select(t => t.Selected).Should().Equal(tickets);
    }

    [Fact]
    public void ViaPartition_WithAStayLengthNotRequested_IsNotOffered()
    {
        // Arrange & Act — every leg sits inside the windows the partition searches, which are
        // the request's envelopes widened by one day. Only the seventeen nights refuse it.
        (IReadOnlyList<Offer> offers, _) = ViaMadrid(departureDay: 3);

        // Assert
        offers.Should().BeEmpty();
    }

    [Fact]
    public void ViaPartition_WithAnOutboundConnectionPastMidnight_IsDatedByTheDepartureFromTheOrigin()
    {
        // Arrange & Act — Paris on the 1st at 22:00, Madrid at midnight, Lima on the 2nd at
        // 03:00. Dated by the departure from Paris this is the requested (1st→20th); dated by
        // the long-haul it would be eighteen nights, never asked for.
        (IReadOnlyList<Offer> offers, Ticket[] tickets) = ViaMadrid(At(1, 22), At(2, 3), At(20, 18));

        // Assert
        offers.Should().ContainSingle().Which.Tickets.Select(t => t.Selected).Should().Equal(tickets);
    }

    [Fact]
    public void ViaPartition_WithAnOvernightConnectionOnTheWayBack_IsDatedByTheDepartureFromTheDestination()
    {
        // Arrange & Act — Lima on the 20th, a night in Madrid, Paris on the 21st. Dated by the
        // day the return leaves Lima this is the requested (1st→20th); dated by the last
        // flight it would be twenty nights, never asked for.
        (IReadOnlyList<Offer> offers, Ticket[] tickets) = ViaMadrid(At(1, 8), At(1, 12), At(21, 8));

        // Assert
        offers.Should().ContainSingle().Which.Tickets.Select(t => t.Selected).Should().Equal(tickets);
    }

    // —————————————————————— CONNECTION TESTS ——————————————————————
    // Paris→Madrid lands at 10:00. A self-transfer in a cabin-only search needs at least two
    // hours and at most twenty-four.

    [Fact]
    public void ViaPartition_WithAConnectionShorterThanTheMinimum_IsNotOffered()
    {
        // Arrange & Act — Lima at 11:00: one hour.
        (IReadOnlyList<Offer> offers, _) = ViaMadrid(At(1, 8), At(1, 11), At(20, 18));

        // Assert
        offers.Should().BeEmpty();
    }

    [Fact]
    public void ViaPartition_WithAConnectionOfExactlyTheMinimum_IsOffered()
    {
        // Arrange & Act — Lima at 12:00: two hours.
        (IReadOnlyList<Offer> offers, Ticket[] tickets) = ViaMadrid(At(1, 8), At(1, 12), At(20, 18));

        // Assert
        offers.Should().ContainSingle().Which.Tickets.Select(t => t.Selected).Should().Equal(tickets);
    }

    [Fact]
    public void ViaPartition_WithAConnectionLongerThanTheMaximum_IsNotOffered()
    {
        // Arrange & Act — Lima the next day at 12:00: twenty-six hours.
        (IReadOnlyList<Offer> offers, _) = ViaMadrid(At(1, 8), At(2, 12), At(20, 18));

        // Assert
        offers.Should().BeEmpty();
    }

    [Fact]
    public void ViaPartition_WithAConnectionOfExactlyTheMaximum_IsOffered()
    {
        // Arrange & Act — Lima the next day at 10:00: twenty-four hours.
        (IReadOnlyList<Offer> offers, Ticket[] tickets) = ViaMadrid(At(1, 8), At(2, 10), At(20, 18));

        // Assert
        offers.Should().ContainSingle().Which.Tickets.Select(t => t.Selected).Should().Equal(tickets);
    }

    // —————————————————————— AIRPORT CHANGE TESTS ——————————————————————

    /// <summary>The known ground route from Roissy to Orly: 1 h 15, 25 EUR.</summary>
    private static readonly Composer WithRoissyToOrly = new(
        Flights.Airports,
        Flights.Policy with
        {
            Transfers = [new AirportTransfer(new AirportCode("CDG"), new AirportCode("ORY"), TimeSpan.FromMinutes(75), new Money(25m, "EUR"))],
        },
        new ExchangeRates([]));

    /// <summary>
    /// From Madrid to Lima through Paris: Madrid→Roissy lands on the 1st at 10:00, the
    /// Orly⇄Lima round trip leaves at <paramref name="toLimaAt"/> and lands back at Orly on
    /// the 20th at 14:00, Orly→Madrid leaves at 18:00. Only the way out changes airport.
    /// </summary>
    private static IReadOnlyList<Offer> ViaParis(Composer composer, DateTimeOffset toLimaAt)
    {
        Ticket toParis = Flights.Ticket(80m, "EUR", Flights.Journey("MAD", "CDG", At(1, 8), duration: 2));
        Ticket longHaul = Flights.Ticket(500m, "EUR",
            Flights.Journey("ORY", "LIM", toLimaAt),
            Flights.Journey("LIM", "ORY", At(20, 2)));
        Ticket fromParis = Flights.Ticket(90m, "EUR", Flights.Journey("ORY", "MAD", At(20, 18), duration: 2));

        var plan = new PartitionPlan(
            new Partition(new AirportCode("CDG"), LegPricing.OneWays, LegPricing.RoundTrip),
            TripSide.Destination);

        return composer.Compose(Request(origins: [new AirportCode("MAD")]), [toParis, longHaul, fromParis], [plan]);
    }

    [Fact]
    public void ViaPartition_ChangingAirportOverAKnownRoute_CostsTheTransferAndWarns()
    {
        // Arrange & Act — Orly at 13:15: the two hours of a self-transfer plus the 1 h 15 drive.
        IReadOnlyList<Offer> offers = ViaParis(WithRoissyToOrly, At(1, 13).AddMinutes(15));

        // Assert — from Roissy to Orly, not the other way round.
        Offer offer = offers.Should().ContainSingle().Subject;
        Costs(offer).Should().Equal((AncillaryKind.GroundTransfer, new Money(25m, "EUR")));
        offer.Warnings.Should().Equal(
            new SelfTransferWarning(2),
            new AirportChangeWarning(new AirportCode("CDG"), new AirportCode("ORY")));
    }

    [Fact]
    public void ViaPartition_ChangingAirportWithoutTimeForTheDrive_IsNotOffered()
    {
        // Arrange & Act — Orly at 13:00: three hours, enough for a self-transfer in one
        // airport, not for one plus the drive.
        IReadOnlyList<Offer> offers = ViaParis(WithRoissyToOrly, At(1, 13));

        // Assert
        offers.Should().BeEmpty();
    }

    [Fact]
    public void ViaPartition_ChangingAirportWithoutAKnownRoute_IsNotOffered()
    {
        // Arrange & Act — the same 13:15 departure, but no ground route is known.
        IReadOnlyList<Offer> offers = ViaParis(Composer, At(1, 13).AddMinutes(15));

        // Assert
        offers.Should().BeEmpty();
    }

    // —————————————————————— SELLER TESTS ——————————————————————

    [Fact]
    public void SingleTicket_SoldBySeveralSellers_SelectsTheCheapestAndListsTheOthers()
    {
        // Arrange — the same flights, the dearer one first: keeping the first seen gives 700.
        Ticket dearer = RoundTrip(1, 20);
        Ticket cheaper = RoundTrip(1, 20) with
        {
            Price = new Money(650m, "EUR"),
            Seller = new Seller("Opodo", SellerKind.Ota),
        };

        // Act
        IReadOnlyList<Offer> offers = SingleTickets(Request(), dearer, cheaper);

        // Assert
        OfferedTicket offered = offers.Should().ContainSingle().Which.Tickets.Should().ContainSingle().Subject;
        offered.Selected.Should().BeSameAs(cheaper);
        offered.Alternatives.Should().ContainSingle().Which.Should().BeSameAs(dearer);
    }

    // —————————————————————— WARNING AND CURRENCY TESTS ——————————————————————

    [Fact]
    public void ViaPartition_WarnsOfEverySelfTransferAndNoProtectedConnection()
    {
        // Arrange — two round trips, Paris⇄Madrid and Madrid⇄Lima, the way to Lima stopping
        // in Montreal on the same ticket. Two self-transfers in Madrid; "tickets minus one"
        // gives 1, "every connection" gives 3.
        Ticket paris = Flights.Ticket(150m, "EUR",
            Flights.Journey("CDG", "MAD", At(1, 8), duration: 2),
            Flights.Journey("MAD", "CDG", At(20, 18), duration: 2));
        Ticket longHaul = Flights.Ticket(500m, "EUR",
            new Journey(Flights.Flight("MAD", "YUL", At(1, 12), duration: 8), Flights.Flight("YUL", "LIM", At(1, 22), duration: 8)),
            Flights.Journey("LIM", "MAD", At(20, 2)));
        var plan = new PartitionPlan(
            new Partition(new AirportCode("MAD"), LegPricing.RoundTrip, LegPricing.RoundTrip),
            TripSide.Destination);

        // Act
        IReadOnlyList<Offer> offers = Composer.Compose(Request(), [paris, longHaul], [plan]);

        // Assert
        offers.Should().ContainSingle().Which.Warnings.Should().Equal(new SelfTransferWarning(2));
    }

    [Fact]
    public void Compose_WithATicketInAnotherCurrency_Throws()
    {
        // Arrange — prices are normalized to the search currency on ingestion.
        Ticket inDollars = RoundTrip(1, 20) with { Price = new Money(700m, "USD") };

        // Act
        Func<IReadOnlyList<Offer>> compose = () => SingleTickets(Request(), inDollars);

        // Assert
        compose.Should().ThrowExactly<ArgumentException>().Which.ParamName.Should().Be("snapshot");
    }

    // —————————————————————— HOTEL NIGHT TESTS ——————————————————————

    [Fact]
    public void ViaPartition_WithALongWaitInTheDay_CostsNoHotelNight()
    {
        // Arrange & Act — landing in Madrid at 10:00, leaving for Lima at 21:00: eleven hours
        // in the day. The duration alone would count a night.
        (IReadOnlyList<Offer> offers, _) = ViaMadrid(At(1, 8), At(1, 21), At(20, 18));

        // Assert
        Offer offer = offers.Should().ContainSingle().Subject;
        offer.AncillaryCosts.Should().BeEmpty();
        offer.Warnings.Should().Equal(new SelfTransferWarning(2));
    }

    [Fact]
    public void ViaPartition_WithAShortWaitHoldingTheNight_CostsNoHotelNight()
    {
        // Arrange & Act — landing in Madrid at 22:00, leaving for Lima the next day at 06:00:
        // eight hours in the terminal. The night alone would count a hotel.
        (IReadOnlyList<Offer> offers, _) = ViaMadrid(At(1, 20), At(2, 6), At(20, 18));

        // Assert
        Offer offer = offers.Should().ContainSingle().Subject;
        offer.AncillaryCosts.Should().BeEmpty();
        offer.Warnings.Should().Equal(new SelfTransferWarning(2));
    }

    [Fact]
    public void ViaPartition_WithALongWaitHoldingTheNight_CostsOneHotelNight()
    {
        // Arrange & Act — landing in Madrid at 20:00, leaving for Lima the next day at 08:00.
        (IReadOnlyList<Offer> offers, _) = ViaMadrid(At(1, 18), At(2, 8), At(20, 18));

        // Assert
        Offer offer = offers.Should().ContainSingle().Subject;
        Costs(offer).Should().Equal((AncillaryKind.HotelNight, new Money(80m, "EUR")));
        offer.Warnings.Should().Equal(
            new SelfTransferWarning(2),
            new OvernightLayoverWarning(new AirportCode("MAD"), TimeSpan.FromHours(12)));
        offer.TotalCost.Should().Be(new Money(750m, "EUR"));
    }

    // —————————————————————— CHECKED BAG TESTS ——————————————————————

    /// <summary>The estimated checked bag of <see cref="Flights.Policy"/>.</summary>
    private static readonly Money Bag = new(45m, "EUR");

    private static SearchRequest WithABag() => Request(baggage: BaggageOption.CheckedBaggages);

    private static Ticket Bagged(Ticket ticket) => ticket with { CheckedBagIncluded = true };

    private static (AncillaryKind Kind, Money Amount)[] Costs(Offer offer) =>
        [.. offer.AncillaryCosts.Select(cost => (cost.Kind, cost.Amount))];

    /// <summary>Via Madrid, the Madrid⇄Lima round trip as the anchor.</summary>
    private static PartitionPlan ViaMadridPlan(LegPricing originSide) => new(
        new Partition(new AirportCode("MAD"), originSide, LegPricing.RoundTrip),
        TripSide.Destination);

    /// <summary>
    /// Madrid⇄Lima, leaving Madrid on the 1st at 12:00 and landing back on the 20th at 14:00:
    /// with a checked bag, five hours to recheck it on each side of a Paris flight landing at
    /// 07:00 or leaving at 19:00.
    /// </summary>
    private static Ticket LongHaul(decimal price = 500m) => Flights.Ticket(price, "EUR",
        Flights.Journey("MAD", "LIM", At(1, 12)),
        Flights.Journey("LIM", "MAD", At(20, 2)));

    private static Ticket ToMadrid(decimal price, int hour) =>
        Flights.Ticket(price, "EUR", Flights.Journey("CDG", "MAD", At(1, hour), duration: 2));

    private static Ticket FromMadrid(decimal price, int hour) =>
        Flights.Ticket(price, "EUR", Flights.Journey("MAD", "CDG", At(20, hour), duration: 2));

    [Fact]
    public void SingleTicket_WithoutABagOnACheckedBagSearch_IsOfferedWithOneEstimatedBag()
    {
        // Arrange — a round trip: one bag per ticket is 45, one per journey would be 90.
        Ticket ticket = RoundTrip(1, 20);

        // Act
        IReadOnlyList<Offer> offers = SingleTickets(WithABag(), ticket);

        // Assert
        Offer offer = offers.Should().ContainSingle().Subject;
        Costs(offer).Should().Equal((AncillaryKind.CheckedBag, Bag));
        offer.TotalCost.Should().Be(new Money(745m, "EUR"));
    }

    [Fact]
    public void SingleTicket_WithABagOnACheckedBagSearch_CostsNoEstimatedBag()
    {
        // Arrange
        Ticket ticket = Bagged(RoundTrip(1, 20));

        // Act
        IReadOnlyList<Offer> offers = SingleTickets(WithABag(), ticket);

        // Assert
        Offer offer = offers.Should().ContainSingle().Subject;
        offer.AncillaryCosts.Should().BeEmpty();
        offer.TotalCost.Should().Be(new Money(700m, "EUR"));
    }

    [Fact]
    public void SingleTicket_WithoutABagOnACabinOnlySearch_CostsNoEstimatedBag()
    {
        // Arrange — the traveller has no bag to check: a fare without one costs nothing more.
        Ticket ticket = RoundTrip(1, 20);

        // Act
        IReadOnlyList<Offer> offers = SingleTickets(Request(), ticket);

        // Assert
        offers.Should().ContainSingle().Which.AncillaryCosts.Should().BeEmpty();
    }

    [Fact]
    public void ViaPartition_OnACheckedBagSearch_AddsOneEstimatedBagPerTicketWithoutOne()
    {
        // Arrange — the round trip and the way out lack a bag, the way back has one: two bags.
        // One per journey would be three, one on every ticket three as well, one on the fares
        // that DO include a bag one.
        Ticket[] tickets = [ToMadrid(80m, hour: 5), LongHaul(), Bagged(FromMadrid(90m, hour: 19))];

        // Act
        IReadOnlyList<Offer> offers = Composer.Compose(WithABag(), tickets, [ViaMadridPlan(LegPricing.OneWays)]);

        // Assert
        Costs(offers.Should().ContainSingle().Subject).Should().Equal(
            (AncillaryKind.CheckedBag, Bag),
            (AncillaryKind.CheckedBag, Bag));
    }

    [Fact]
    public void SingleTicket_SoldWithAndWithoutABag_SelectsTheCheaperOnceTheBagIsBought()
    {
        // Arrange — the same flights: 680 without a bag is 725 once it is bought, more than the
        // 700 fare that includes one. Comparing the fares alone would select the 680.
        Ticket withoutABag = RoundTrip(1, 20) with
        {
            Price = new Money(680m, "EUR"),
            Seller = new Seller("Opodo", SellerKind.Ota),
        };
        Ticket withABag = Bagged(RoundTrip(1, 20));

        // Act
        IReadOnlyList<Offer> offers = SingleTickets(WithABag(), withoutABag, withABag);

        // Assert
        OfferedTicket offered = offers.Should().ContainSingle().Which.Tickets.Should().ContainSingle().Subject;
        offered.Selected.Should().BeSameAs(withABag);
        offered.Alternatives.Should().ContainSingle().Which.Should().BeSameAs(withoutABag);
    }

    [Fact]
    public void ViaPartition_KeepingOneWayOutPerAnchor_KeepsTheCheaperOnceTheBagIsBought()
    {
        // Arrange — two ways to Madrid: 100 without a bag (145 with it), 130 with one.
        Ticket withoutABag = ToMadrid(100m, hour: 5);
        Ticket withABag = Bagged(ToMadrid(130m, hour: 4));
        Ticket longHaul = Bagged(LongHaul());
        Ticket back = Bagged(FromMadrid(90m, hour: 19));

        // Act
        IReadOnlyList<Offer> offers = Composer.Compose(
            WithABag(), [withoutABag, withABag, longHaul, back], [ViaMadridPlan(LegPricing.OneWays)], alternativesPerSide: 1);

        // Assert
        offers.Should().ContainSingle().Which.Tickets.Select(t => t.Selected).Should().Equal(withABag, longHaul, back);
    }

    [Fact]
    public void ViaPartition_KeepingOneRoundTripPerAnchor_KeepsTheCheaperOnceTheBagIsBought()
    {
        // Arrange — two Paris⇄Madrid round trips: 150 without a bag (195 with it), 180 with one.
        Ticket withoutABag = Flights.Ticket(150m, "EUR",
            Flights.Journey("CDG", "MAD", At(1, 5), duration: 2),
            Flights.Journey("MAD", "CDG", At(20, 19), duration: 2));
        Ticket withABag = Bagged(Flights.Ticket(180m, "EUR",
            Flights.Journey("CDG", "MAD", At(1, 4), duration: 2),
            Flights.Journey("MAD", "CDG", At(20, 20), duration: 2)));
        Ticket longHaul = Bagged(LongHaul());

        // Act
        IReadOnlyList<Offer> offers = Composer.Compose(
            WithABag(), [withoutABag, withABag, longHaul], [ViaMadridPlan(LegPricing.RoundTrip)], alternativesPerSide: 1);

        // Assert
        offers.Should().ContainSingle().Which.Tickets.Select(t => t.Selected).Should().Equal(withABag, longHaul);
    }
}
