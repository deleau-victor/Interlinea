using Api.Contracts;
using Domain.Fares;
using Domain.Search;
using Domain.Search.Planning;

namespace Api.IntegrationTests;

/// <summary>
/// The wire and the jsonb columns carry DTOs; what matters is that the domain object comes
/// back whole, and that an invalid one is refused with the domain's own exception.
/// </summary>
public sealed class ContractMappingTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static T ThroughJson<T>(T value) => ContractJson.Deserialize<T>(ContractJson.Serialize(value));

    [Fact]
    public void Criteria_ThroughJson_KeepTheTripsTheRequestAsksFor()
    {
        // Arrange — every criterion away from its default, so that a dropped one shows.
        var original = new SearchRequest(
            [new AirportCode("ORY"), new AirportCode("CDG")],
            new AirportCode("LIM"),
            new DateRange(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 3)),
            [20, 19],
            Enum.GetValues<DayOfWeek>().Where(day => day != DayOfWeek.Tuesday),
            [DayOfWeek.Monday, DayOfWeek.Sunday, DayOfWeek.Tuesday],
            BaggageOption.CheckedBaggages,
            USD,
            Now,
            ReturnAirportOption.SameAirport);

        // Act
        SearchRequest restored = ThroughJson(SearchCriteriaDto.Of(original)).ToDomain(Now);

        // Assert
        restored.Candidates.Select(trip => (trip.Origin, trip.Departure, trip.Return))
            .Should().Equal(original.Candidates.Select(trip => (trip.Origin, trip.Departure, trip.Return)));
        restored.Baggage.Should().Be(BaggageOption.CheckedBaggages);
        restored.Currency.Should().Be(USD);
        restored.ReturnAirport.Should().Be(ReturnAirportOption.SameAirport);
    }

    [Fact]
    public void Criteria_WithoutOrigins_AreRefused()
    {
        // Arrange — a member left out of the JSON arrives as null.
        SearchCriteriaDto criteria = ContractJson.Deserialize<SearchCriteriaDto>(
            """{ "destination": "LIM", "departureFrom": "2026-12-01", "departureTo": "2026-12-03", "nights": [19], "departureDays": ["Monday"], "returnDays": ["Monday"], "baggage": "CabinOnly", "currency": "EUR" }""");

        // Act
        Func<SearchRequest> request = () => criteria.ToDomain(Now);

        // Assert
        request.Should().ThrowExactly<ArgumentException>().Which.ParamName.Should().Be(nameof(SearchCriteriaDto.Origins));
    }

    [Fact]
    public void Ticket_ThroughJson_KeepsWhatWasBought()
    {
        // Arrange — a codeshare flight with its product attributes, an agency price with the bag
        // included and a link: everything the offer will show.
        var flight = new Segment(
            FlightDesignator.Parse("AF123"), new CarrierCode("KL"), [FlightDesignator.Parse("KL4567")],
            new AirportCode("CDG"), new AirportCode("LIM"),
            Flights.At("CDG", 1, 10), Flights.At("LIM", 1, 16, 30), Cabin.PremiumEconomy)
        {
            Aircraft = "A350",
            Co2Grams = 512_000,
        };
        var original = new Ticket(
            Guid.NewGuid(), [new Journey(flight)], new Money(812.40m, EUR),
            new Seller("Opodo", SellerKind.Ota), CheckedBagIncluded: true, Now)
        {
            BookingLink = new Uri("https://example.test/book/42"),
        };
        var id = Guid.NewGuid();

        // Act
        Ticket restored = ThroughJson(TicketDto.Of(original)).ToDomain(id);

        // Assert
        restored.Id.Should().Be(id);
        restored.Key.Should().Be(original.Key);
        restored.Price.Should().Be(new Money(812.40m, EUR));
        restored.Seller.Should().Be(new Seller("Opodo", SellerKind.Ota));
        restored.CheckedBagIncluded.Should().BeTrue();
        restored.BookingLink.Should().Be(new Uri("https://example.test/book/42"));
        restored.ObservedAt.Should().Be(Now);
        Segment segment = restored.FirstJourney.Segments.Should().ContainSingle().Subject;
        segment.Codeshares.Should().Equal(FlightDesignator.Parse("KL4567"));
        segment.Cabin.Should().Be(Cabin.PremiumEconomy);
        segment.Aircraft.Should().Be("A350");
        segment.ArrivalAt.Offset.Should().Be(TimeSpan.FromHours(-5));
    }

    [Fact]
    public void Sighting_WithAFlightLandingBeforeItLeaves_IsRefused()
    {
        // Arrange
        var flight = new SegmentDto("AF123", "AF", [], "CDG", "LIM",
            new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero),
            Cabin.Economy);
        var sighting = new SightingDto([new JourneyDto([flight])], new MoneyDto(600m, "EUR"));

        // Act
        Func<PriceSighting> domain = () => sighting.ToDomain();

        // Assert
        domain.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void PriceQuery_ThroughJson_KeepsItsDatesAndBounds()
    {
        // Arrange
        var original = new PriceQuery(
            new Route(new AirportCode("CDG"), new AirportCode("MAD")), TripType.RoundTrip,
            DateRange.Unique(new DateOnly(2026, 12, 2)), DateRange.Unique(new DateOnly(2026, 12, 20)),
            BaggageOption.CheckedBaggages)
        {
            ArriveBefore = new TimeOnly(10, 0),
            ReturnDepartAfter = new TimeOnly(16, 0),
        };

        // Act
        PriceQuery restored = ThroughJson(PriceQueryDto.Of(original)).ToDomain();

        // Assert
        restored.Should().Be(original);
    }

    [Fact]
    public void Json_NamesEnumsAndUsesCamelCase()
    {
        // Arrange — the samples in contracts/ and the jsonb columns read this way.
        PriceQueryDto query = new("CDG", "LIM", TripType.RoundTrip,
            new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 20),
            BaggageOption.CabinOnly);

        // Act
        string json = ContractJson.Serialize(query);

        // Assert
        json.Should().Contain("\"tripType\":\"RoundTrip\"").And.Contain("\"baggage\":\"CabinOnly\"");
    }
}
