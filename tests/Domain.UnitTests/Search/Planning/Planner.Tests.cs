using Domain.Search;
using Domain.Search.Planning;
using Domain.Search.Planning.Hubs;
using Domain.Search.Planning.Partitions;

namespace Domain.UnitTests.Search.Planning;

public sealed class PlannerTests
{
    private static readonly CurrencyCode Pivot = EUR;
    private static readonly DateTimeOffset Now = new(2026, 11, 16, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Yesterday = Now.AddDays(-1);
    private static ExchangeRates Rates => new([(EUR, USD, 1.10m)]);

    private static Planner NewPlanner(ProbePolicy? probes = null) => new(
        Flights.Airports, Flights.Policy, probes ?? new ProbePolicy(2000, 4000), TimeSpan.FromDays(30), Rates, Pivot);

    private static (Route Leg, TripType Type)[] Probed(IEnumerable<PriceQuery> queries) =>
        [.. queries.Select(query => (query.Route, query.TripType))];

    /// <summary>
    /// Leaving between the 1st and the 3rd of December for 19 nights, every weekday accepted:
    /// three candidates, coming back on the 20th, the 21st and the 22nd. The envelopes are the
    /// same as the two date ranges this request used to carry, but it now asks for three trips
    /// where the two ranges admitted nine.
    /// </summary>
    private static SearchRequest Request(CurrencyCode currency, params string[] origins) => new(
        origins.Select(origin => new AirportCode(origin)),
        new AirportCode("LIM"),
        new DateRange(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 3)),
        [19],
        AllDays,
        AllDays,
        BaggageOption.CabinOnly,
        currency,
        Now);

    private static DayOfWeek[] AllDays => Enum.GetValues<DayOfWeek>();

    /// <summary>The departure envelope of <see cref="Request"/>: the 1st to the 3rd.</summary>
    private static DateRange ProbedOutbound => new(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 3));

    /// <summary>The return envelope of <see cref="Request"/>: the 20th to the 22nd.</summary>
    private static DateRange ProbedReturn => new(new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 22));

    /// <summary>
    /// A profile for MAD held in the pivot currency: 210 of one-ways, then a 620 round trip,
    /// probed for the envelopes of <see cref="Request"/>.
    /// </summary>
    private static HubProfile MadridProfile() => new(
        new AirportCode("MAD"),
        new HashSet<CityCode> { new("PAR") },
        new AirportCode("LIM"),
        ProbedOutbound,
        ProbedReturn,
        new LegProfile(new Money(210m, Pivot), null, Journeys: 4, Days: 1),
        new LegProfile(null, new Money(620m, Pivot), Journeys: 1, Days: 1),
        Yesterday);

    /// <summary>
    /// What the cheap sweep brings back on both sides of MAD, in the search currency:
    /// two one-ways on the feeder, one round trip on the long haul.
    /// </summary>
    private static PriceSighting[] MadridProbes(CurrencyCode currency) =>
    [
        Sighting(110m, currency, Flights.Journey("CDG", "MAD", Day(1, 8), duration: 2)),
        Sighting(100m, currency, Flights.Journey("MAD", "CDG", Day(20, 18), duration: 2)),
        Sighting(660m, currency,
            Flights.Journey("MAD", "LIM", Day(1, 12)),
            Flights.Journey("LIM", "MAD", Day(20, 2))),
    ];

    private static PriceSighting Sighting(decimal price, CurrencyCode currency, params Journey[] journeys) =>
        new(journeys, new Money(price, currency));

    private static DateTimeOffset Day(int day, int hour) =>
        new(2026, 12, day, hour, 0, 0, TimeSpan.Zero);

    private static SearchRequest RequestTo(string destination, params string[] origins) => new(
        origins.Select(origin => new AirportCode(origin)),
        new AirportCode(destination),
        new DateRange(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 3)),
        [19],
        AllDays,
        AllDays,
        BaggageOption.CabinOnly,
        Pivot,
        Now);

    // —————————————————————— PIVOT CURRENCY TESTS ——————————————————————

    [Fact]
    public void SelectPartitions_WithAProfileCachedInThePivotCurrency_ReturnsItsFloorInTheSearchCurrency()
    {
        // Arrange & Act
        PartitionSelection selection = NewPlanner().SelectPartitions(
            Request(USD, "CDG"), [new AirportCode("MAD")], [MadridProfile()], new Money(1100m, USD));

        // Assert
        selection.Retained.Should().ContainSingle()
                 .Which.Floor.Should().Be(new Money(913m, USD));
    }

    [Fact]
    public void SelectPartitions_WithAFloorAboveTheBestKnownPriceInAnotherCurrency_PrunesTheCandidate()
    {
        // Arrange & Act
        PartitionSelection selection = NewPlanner().SelectPartitions(
            Request(USD, "CDG"), [new AirportCode("MAD")], [MadridProfile()], new Money(900m, USD));

        // Assert
        selection.Retained.Should().BeEmpty();
        selection.Pruned.Should().ContainSingle();
    }

    [Fact]
    public void Profile_WithProbesInAnotherCurrency_StoresItsFloorsInThePivotCurrency()
    {
        // Arrange & Act
        HubProfile profile = NewPlanner().Profile(
            Request(USD, "CDG"), new AirportCode("MAD"), MadridProbes(USD));

        // Assert
        profile.Currency.Should().Be(Pivot);
        profile.Candidates(Rates, Pivot).Should().ContainSingle()
               .Which.Floor.Should().Be(new Money(790.91m, Pivot));
    }

    // —————————————————————— ONE-WAYS AND ROUND TRIPS TESTS ——————————————————————

    [Fact]
    public void Profile_WithARoundTripOnASideAlsoProbedAsOneWays_DoesNotCountItAmongTheOneWays()
    {
        // Arrange
        // A side whose distance falls between the two probe thresholds is swept in BOTH modes, so the sweep brings back one-ways and round trips on the same side.
        // On a long haul the round trip is the cheaper of the two: counted among the one-ways it would become their floor, and the two modes would stop being distinguishable.
        PriceSighting[] probes =
        [
            // Origin side, one-ways only: 110 + 100 = 210.
            Sighting(110m, Pivot, Flights.Journey("CDG", "MAD", Day(1, 8), duration: 2)),
            Sighting(100m, Pivot, Flights.Journey("MAD", "CDG", Day(20, 18), duration: 2)),

            // Destination side as two one-ways: 700 + 100 = 800.
            Sighting(700m, Pivot, Flights.Journey("MAD", "LIM", Day(1, 12))),
            Sighting(100m, Pivot, Flights.Journey("LIM", "MAD", Day(20, 2))),

            // The same destination side as one round trip, on other flights: 620, cheaper.
            Sighting(620m, Pivot,
                Flights.Journey("MAD", "LIM", Day(1, 14)),
                Flights.Journey("LIM", "MAD", Day(20, 4))),
        ];

        // Act
        HubProfile profile = NewPlanner().Profile(Request(Pivot, "CDG"), new AirportCode("MAD"), probes);

        // Assert
        // 210 + 620 for the round trip, 210 + 800 for the pair of one-ways.
        // Were the round trip read as a one-way, the one-ways floor would be 720, not 800.
        profile.Candidates(Rates, Pivot).Select(candidate => candidate.Floor)
               .Should().Equal([new Money(830m, Pivot), new Money(1010m, Pivot)]);
    }

    // —————————————————————— ORIGIN CITY KEY TESTS ——————————————————————

    [Fact]
    public void SelectPartitions_WithAProfileProbedFromOneAirportOfACity_ServesASearchOnTheWholeCity()
    {
        // Arrange & Act — the profile was probed for PAR; the search accepts CDG and ORY,
        // which are both Paris, so the cached profile matches and nothing is re-probed.
        PartitionSelection selection = NewPlanner().SelectPartitions(
            Request(Pivot, "CDG", "ORY"), [new AirportCode("MAD")], [MadridProfile()], new Money(1100m, Pivot));

        // Assert
        selection.Retained.Should().ContainSingle();
        selection.ToProbe.Should().BeEmpty();
    }

    [Fact]
    public void SelectPartitions_WithAProfileProbedFromAnotherCity_AsksToProbeTheHubAgain()
    {
        // Arrange — a profile probed from Madrid itself, read by a search leaving from Paris.
        HubProfile fromMadrid = new(
            new AirportCode("MAD"), new HashSet<CityCode> { new("MAD") }, new AirportCode("LIM"),
            ProbedOutbound, ProbedReturn,
            new LegProfile(new Money(210m, Pivot), null, Journeys: 4, Days: 1),
            new LegProfile(null, new Money(620m, Pivot), Journeys: 1, Days: 1),
            Yesterday);

        // Act
        PartitionSelection selection = NewPlanner().SelectPartitions(
            Request(Pivot, "CDG"), [new AirportCode("MAD")], [fromMadrid], new Money(1100m, Pivot));

        // Assert
        selection.Retained.Should().BeEmpty();
        selection.ToProbe.Should().Equal([new AirportCode("MAD")]);
    }

    [Fact]
    public void SelectPartitions_WithADestinationMissingFromTheAirportCatalog_DoesNotNeedIt()
    {
        // Arrange — the origin city key is computed from the ORIGINS alone. Obtaining it by
        // building a partition hubbed on the destination made this call depend on a destination
        // the catalog may not know.
        SearchRequest request = RequestTo("BOG", "CDG");

        // Act
        Func<PartitionSelection> selection = () => NewPlanner().SelectPartitions(request, [], [], null);

        // Assert
        selection.Should().NotThrow();
    }

    // —————————————————————— PROBE MODE TESTS ——————————————————————

    [Fact]
    public void ProbeQueries_WithBothLegsAboveTheRoundTripThreshold_ProbesARoundTripOnEachSide()
    {
        // Arrange & Act
        // CDG-YUL is 5523 km and YUL-LIM 6402 km, both above 4000, so each side is probed as a round trip.
        // This is the partition the old hub enum could not say.
        IReadOnlyList<PriceQuery> probes = NewPlanner().ProbeQueries(Request(Pivot, "CDG"), new AirportCode("YUL"));

        // Assert
        // The routes, not only the count: a mode applied to the wrong side, or a leg probed in the wrong direction, leaves the count untouched.
        (Route, TripType)[] expected =
        [
            (new Route("CDG", "YUL"), TripType.RoundTrip),
            (new Route("YUL", "LIM"), TripType.RoundTrip),
        ];
        Probed(probes).Should().BeEquivalentTo(expected);
    }

    [Fact]
    public void ProbeQueries_WithAShortHaulFeederAndALongHaul_ProbesOneWaysOnTheFeederAndARoundTripOnTheLongHaul()
    {
        // Arrange & Act
        // CDG-MAD is 1054 km, below 2000 and MAD-LIM is 9526 km, above 4000.
        IReadOnlyList<PriceQuery> probes = NewPlanner().ProbeQueries(Request(Pivot, "CDG"), new AirportCode("MAD"));

        // Assert
        (Route, TripType)[] expected =
        [
            (new Route("CDG", "MAD"), TripType.OneWay),
            (new Route("MAD", "CDG"), TripType.OneWay),
            (new Route("MAD", "LIM"), TripType.RoundTrip),
        ];
        Probed(probes).Should().BeEquivalentTo(expected);
    }

    [Fact]
    public void ProbeQueries_SearchesEachLegOnItsOwnDateWindow()
    {
        // Arrange
        // The request leaves between the 1st and the 3rd, returns between the 20th and the 22nd.
        IReadOnlyList<PriceQuery> probes = NewPlanner().ProbeQueries(Request(Pivot, "CDG"), new AirportCode("MAD"));

        // Act
        PriceQuery toHub = probes.Single(query => query.Route == new Route("CDG", "MAD"));
        PriceQuery fromHub = probes.Single(query => query.Route == new Route("MAD", "CDG"));
        PriceQuery longHaul = probes.Single(query => query.Route == new Route("MAD", "LIM"));

        // Assert
        // The back leg searches the RETURN dates, never the outbound ones.
        // The leg beyond the hub is extended by the one day a self-transfer may spill over.
        toHub.Departure.Should().Be(new DateRange(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 3)));
        fromHub.Departure.Should().Be(new DateRange(new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 23)));
        longHaul.Departure.Should().Be(new DateRange(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 4)));
        longHaul.Return.Should().Be(new DateRange(new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 22)));
    }

    [Fact]
    public void ProbeQueries_WithALegBetweenTheTwoThresholds_ProbesThatSideInBothModes()
    {
        // Arrange
        // Thresholds moved so that CDG-MAD (1054 km) falls between them.
        // This is the branch of the policy that neither case above reaches, and the one the whole one-way versus round-trip distinction rests on: the same side comes back priced both ways.
        IReadOnlyList<PriceQuery> probes = NewPlanner(new ProbePolicy(500, 2000))
            .ProbeQueries(Request(Pivot, "CDG"), new AirportCode("MAD"));

        // Assert
        (Route, TripType)[] expected =
        [
            (new Route("CDG", "MAD"), TripType.OneWay),
            (new Route("MAD", "CDG"), TripType.OneWay),
            (new Route("CDG", "MAD"), TripType.RoundTrip),
            (new Route("MAD", "LIM"), TripType.RoundTrip),
        ];
        Probed(probes).Should().BeEquivalentTo(expected);
    }

    [Fact]
    public void ProbeQueries_WithOriginsAtVeryDifferentDistances_ChoosesTheModesOnTheLongestLeg()
    {
        // Arrange
        // Paris and Montreal as alternative departures, Madrid as the hub: 1054 km against about 5600.
        // One mode is picked for the whole side, from the LONGEST leg, so the side is probed as a round trip.
        IReadOnlyList<PriceQuery> probes = NewPlanner()
            .ProbeQueries(Request(Pivot, "CDG", "YUL"), new AirportCode("MAD"));

        // Assert
        (Route, TripType)[] expected =
        [
            (new Route("CDG", "MAD"), TripType.RoundTrip),
            (new Route("YUL", "MAD"), TripType.RoundTrip),
            (new Route("MAD", "LIM"), TripType.RoundTrip),
        ];
        Probed(probes).Should().BeEquivalentTo(expected);
    }

    // —————————————————————— DATE COVERAGE TESTS ——————————————————————

    private static DateRange December(int from, int to) => new(new DateOnly(2026, 12, from), new DateOnly(2026, 12, to));

    /// <summary>A search from Roissy to Lima whose dates and baggage each test states.</summary>
    private static SearchRequest Search(
        DateRange window,
        int[] nights,
        IEnumerable<DayOfWeek>? departureDays = null,
        IEnumerable<DayOfWeek>? returnDays = null,
        BaggageOption baggage = BaggageOption.CabinOnly) => new(
        [new AirportCode("CDG")],
        new AirportCode("LIM"),
        window,
        nights,
        departureDays ?? AllDays,
        returnDays ?? AllDays,
        baggage,
        Pivot,
        Now);

    private static PartitionSelection SelectFromMadridProfile(SearchRequest request) =>
        NewPlanner().SelectPartitions(request, [new AirportCode("MAD")], [MadridProfile()], new Money(1100m, Pivot));

    [Fact]
    public void SelectPartitions_WithDeparturesBeyondTheProbedOnes_AsksToProbeTheHubAgain()
    {
        // Arrange — eighteen or nineteen nights from the 1st to the 4th, back on a Sunday, a
        // Monday or a Tuesday only: the returns stay within the 20th-22nd the profile measured,
        // and only the departures overrun it, by the 4th.
        SearchRequest request = Search(December(1, 4), [18, 19],
            returnDays: [DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday]);
        request.OutboundDates.Should().Be(December(1, 4));
        request.ReturnDates.Should().Be(December(20, 22));

        // Act
        PartitionSelection selection = SelectFromMadridProfile(request);

        // Assert
        selection.Retained.Should().BeEmpty();
        selection.ToProbe.Should().Equal([new AirportCode("MAD")]);
    }

    [Fact]
    public void SelectPartitions_WithReturnsBeyondTheProbedOnes_AsksToProbeTheHubAgain()
    {
        // Arrange — nineteen or twenty nights from the 1st to the 3rd: the departures are the
        // ones the profile measured, and only the returns overrun it, by the 23rd.
        SearchRequest request = Search(December(1, 3), [19, 20]);
        request.OutboundDates.Should().Be(December(1, 3));
        request.ReturnDates.Should().Be(December(20, 23));

        // Act
        PartitionSelection selection = SelectFromMadridProfile(request);

        // Assert
        selection.Retained.Should().BeEmpty();
        selection.ToProbe.Should().Equal([new AirportCode("MAD")]);
    }

    [Fact]
    public void SelectPartitions_WithDatesInsideTheProbedOnes_ReusesTheProfile()
    {
        // Arrange — leaving on the 2nd only, back on the 21st: a floor measured on the 1st-3rd
        // and the 20th-22nd is a minimum over more flights, so still a lower bound here. A rule
        // asking for the SAME dates would probe Madrid again for nothing.
        SearchRequest request = Search(December(2, 2), [19]);

        // Act
        PartitionSelection selection = SelectFromMadridProfile(request);

        // Assert
        selection.Retained.Should().ContainSingle().Which.Floor.Should().Be(new Money(830m, Pivot));
        selection.ToProbe.Should().BeEmpty();
    }

    [Fact]
    public void SelectPartitions_WithANewerProfileOnOtherDates_ReusesTheOlderOneThatCovers()
    {
        // Arrange — a profile probed an hour ago for mid-December, cheaper at 100 + 300, and
        // yesterday's profile for the dates searched, at 210 + 620. Keeping the newest per hub
        // BEFORE checking the dates would drop yesterday's and probe Madrid again.
        HubProfile midDecember = new(
            new AirportCode("MAD"), new HashSet<CityCode> { new("PAR") }, new AirportCode("LIM"),
            December(10, 12), December(29, 31),
            new LegProfile(new Money(100m, Pivot), null, Journeys: 4, Days: 1),
            new LegProfile(null, new Money(300m, Pivot), Journeys: 1, Days: 1),
            Now.AddHours(-1));

        // Act
        PartitionSelection selection = NewPlanner().SelectPartitions(
            Request(Pivot, "CDG"), [new AirportCode("MAD")], [MadridProfile(), midDecember], new Money(1100m, Pivot));

        // Assert
        selection.Retained.Should().ContainSingle().Which.Floor.Should().Be(new Money(830m, Pivot));
        selection.ToProbe.Should().BeEmpty();
    }

    [Fact]
    public void Profile_RecordsTheDateEnvelopesOfTheRequest()
    {
        // Arrange — Tuesday refused: the window opens on the 1st but the first departure is the
        // 2nd. The envelopes are the 2nd-3rd and the 21st-22nd; the window would be the 1st-3rd,
        // and the probed legs beyond the hub, widened by a day, the 2nd-4th and the 21st-23rd.
        SearchRequest request = Search(December(1, 3), [19],
            departureDays: AllDays.Where(day => day != DayOfWeek.Tuesday));

        // Act
        HubProfile profile = NewPlanner().Profile(request, new AirportCode("MAD"), []);

        // Assert
        profile.OutboundWindow.Should().Be(December(2, 3));
        profile.ReturnWindow.Should().Be(December(21, 22));
    }

    // —————————————————————— BAGGAGE TESTS ——————————————————————

    [Fact]
    public void ProbeQueries_ForACheckedBaggageSearch_ProbesCabinOnly()
    {
        // Arrange — a hub profile measures what the TICKET costs; a bag is a near fixed cost on
        // a given kind of flight. Probed cabin only, one profile serves both baggage options.
        SearchRequest request = Search(December(1, 3), [19], baggage: BaggageOption.CheckedBaggages);

        // Act
        IReadOnlyList<PriceQuery> probes = NewPlanner().ProbeQueries(request, new AirportCode("MAD"));

        // Assert
        probes.Select(query => query.Baggage).Should().NotBeEmpty().And.OnlyContain(baggage => baggage == BaggageOption.CabinOnly);
    }

    [Fact]
    public void AnchorQueries_ForACheckedBaggageSearch_KeepsTheRequestedBaggage()
    {
        // Arrange — only the probes ignore the bag: the anchor is a price the traveller may book.
        SearchRequest request = Search(December(1, 3), [19], baggage: BaggageOption.CheckedBaggages);
        var plan = new PartitionPlan(
            new Partition(new AirportCode("MAD"), LegPricing.OneWays, LegPricing.RoundTrip),
            TripSide.Destination);

        // Act
        IReadOnlyList<PriceQuery> anchors = NewPlanner().AnchorQueries(request, plan);

        // Assert
        anchors.Select(query => query.Baggage).Should().NotBeEmpty().And.OnlyContain(baggage => baggage == BaggageOption.CheckedBaggages);
    }

    // —————————————————————— POSITIONING BOUNDS TESTS ——————————————————————
    // Via Madrid, the Madrid⇄Lima round trip as the anchor: the Paris legs are sought around it.

    private static PartitionPlan ViaMadridAnchoredOnLima(LegPricing parisSide) => new(
        new Partition(new AirportCode("MAD"), parisSide, LegPricing.RoundTrip),
        TripSide.Destination);

    /// <summary>Madrid→Lima leaving at <paramref name="leavesMadrid"/>, Lima→Madrid landing 12 hours after <paramref name="leavesLima"/>.</summary>
    private static Ticket Anchor(DateTimeOffset leavesMadrid, DateTimeOffset leavesLima, decimal price = 500m) =>
        Flights.Ticket(price, Pivot,
            Flights.Journey("MAD", "LIM", leavesMadrid),
            Flights.Journey("LIM", "MAD", leavesLima));

    /// <summary>Madrid on the 2nd at 12:00, back in Madrid on the 20th at 14:00.</summary>
    private static Ticket AnchorOnTheSecond(decimal price = 500m) => Anchor(Day(2, 12), Day(20, 2), price);

    private static PriceQuery OneWayQuery(string from, string to, int day, BaggageOption baggage = BaggageOption.CabinOnly) =>
        new(new Route(from, to), TripType.OneWay, DateRange.Unique(new DateOnly(2026, 12, day)), null, baggage);

    private static IReadOnlyList<PriceQuery> Positioning(
        Ticket[] anchors, LegPricing parisSide = LegPricing.OneWays,
        BaggageOption baggage = BaggageOption.CabinOnly, Money? bestKnownPrice = null) =>
        NewPlanner().PositioningQueries(
            Search(December(1, 3), [19], baggage: baggage), ViaMadridAnchoredOnLima(parisSide), anchors, bestKnownPrice);

    [Fact]
    public void PositioningQueries_InCabinOnly_BoundTheParisLegsTwoHoursFromTheAnchor()
    {
        // Arrange & Act — Paris→Madrid must land before the 12:00 departure, Madrid→Paris
        // leave after the 14:00 arrival: "arrive before" on the way out, "depart after" back.
        IReadOnlyList<PriceQuery> queries = Positioning([AnchorOnTheSecond()]);

        // Assert
        queries.Should().BeEquivalentTo(new[]
        {
            OneWayQuery("CDG", "MAD", 2) with { ArriveBefore = new TimeOnly(10, 0) },
            OneWayQuery("MAD", "CDG", 20) with { DepartAfter = new TimeOnly(16, 0) },
        });
    }

    [Fact]
    public void PositioningQueries_WithACheckedBag_BoundTheParisLegsFourHoursFromTheAnchor()
    {
        // Arrange & Act
        IReadOnlyList<PriceQuery> queries = Positioning([AnchorOnTheSecond()], baggage: BaggageOption.CheckedBaggages);

        // Assert
        queries.Should().BeEquivalentTo(new[]
        {
            OneWayQuery("CDG", "MAD", 2, BaggageOption.CheckedBaggages) with { ArriveBefore = new TimeOnly(8, 0) },
            OneWayQuery("MAD", "CDG", 20, BaggageOption.CheckedBaggages) with { DepartAfter = new TimeOnly(18, 0) },
        });
    }

    [Fact]
    public void PositioningQueries_WithABoundBeforeTheDepartureWindow_SkipsThatLegOnly()
    {
        // Arrange & Act — leaving Madrid on the 1st at 01:00, Paris→Madrid would have to land
        // on November 30th at 23:00, before the first accepted departure.
        IReadOnlyList<PriceQuery> queries = Positioning([Anchor(Day(1, 1), Day(20, 2))]);

        // Assert
        queries.Should().BeEquivalentTo(new[]
        {
            OneWayQuery("MAD", "CDG", 20) with { DepartAfter = new TimeOnly(16, 0) },
        });
    }

    [Fact]
    public void PositioningQueries_WithAnAnchorAtTheBestKnownPrice_QueriesNothing()
    {
        // Arrange & Act — 500 cannot beat an offer already found at 500.
        IReadOnlyList<PriceQuery> queries = Positioning([AnchorOnTheSecond(500m)], bestKnownPrice: new Money(500m, Pivot));

        // Assert
        queries.Should().BeEmpty();
    }

    [Fact]
    public void PositioningQueries_WithAnAnchorBelowTheBestKnownPrice_QueriesAroundIt()
    {
        // Arrange & Act
        IReadOnlyList<PriceQuery> queries = Positioning([AnchorOnTheSecond(500m)], bestKnownPrice: new Money(501m, Pivot));

        // Assert
        queries.Should().BeEquivalentTo(new[]
        {
            OneWayQuery("CDG", "MAD", 2) with { ArriveBefore = new TimeOnly(10, 0) },
            OneWayQuery("MAD", "CDG", 20) with { DepartAfter = new TimeOnly(16, 0) },
        });
    }

    [Fact]
    public void PositioningQueries_WithTwoAnchorsOnTheSameDays_MergesIntoTheBoundsThatCoverBoth()
    {
        // Arrange — leaving Madrid at 12:00 or 15:00, landing back at 14:00 or 17:00. One query
        // per leg covers both anchors: the LATEST "arrive before" (13:00, not 10:00) and the
        // EARLIEST "depart after" (16:00, not 19:00).
        Ticket[] anchors = [Anchor(Day(2, 12), Day(20, 2)), Anchor(Day(2, 15), Day(20, 5))];

        // Act
        IReadOnlyList<PriceQuery> queries = Positioning(anchors);

        // Assert
        queries.Should().BeEquivalentTo(new[]
        {
            OneWayQuery("CDG", "MAD", 2) with { ArriveBefore = new TimeOnly(13, 0) },
            OneWayQuery("MAD", "CDG", 20) with { DepartAfter = new TimeOnly(16, 0) },
        });
    }

    [Fact]
    public void PositioningQueries_WithTheParisSideAsARoundTrip_BoundsBothItsDirections()
    {
        // Arrange & Act
        IReadOnlyList<PriceQuery> queries = Positioning([AnchorOnTheSecond()], parisSide: LegPricing.RoundTrip);

        // Assert
        queries.Should().BeEquivalentTo(new[]
        {
            new PriceQuery(
                new Route("CDG", "MAD"), TripType.RoundTrip,
                DateRange.Unique(new DateOnly(2026, 12, 2)), DateRange.Unique(new DateOnly(2026, 12, 20)),
                BaggageOption.CabinOnly)
            {
                ArriveBefore = new TimeOnly(10, 0),
                ReturnDepartAfter = new TimeOnly(16, 0),
            },
        });
    }

    [Fact]
    public void PositioningQueries_BoundTheParisLegsInTheLocalTimeOfMadrid()
    {
        // Arrange — the anchor leaves Madrid on the 2nd at 00:30 and lands back in Madrid on the
        // 20th at 22:30, Madrid time. Read in UTC the bounds would be 21:30 on the 1st, and
        // 23:30 on the 20th instead of 00:30 on the 21st: the wrong time, then the wrong day.
        Ticket anchor = Flights.Ticket(500m, Pivot,
            Flights.Journey("MAD", "LIM", Flights.At("MAD", 2, 0, 30), Flights.At("LIM", 2, 7, 30)),
            Flights.Journey("LIM", "MAD", Flights.At("LIM", 20, 4, 30), Flights.At("MAD", 20, 22, 30)));

        // Act
        IReadOnlyList<PriceQuery> queries = Positioning([anchor]);

        // Assert
        queries.Should().BeEquivalentTo(new[]
        {
            OneWayQuery("CDG", "MAD", 1) with { ArriveBefore = new TimeOnly(22, 30) },
            OneWayQuery("MAD", "CDG", 21) with { DepartAfter = new TimeOnly(0, 30) },
        });
    }

    // —————————————————————— OVERNIGHT FALLBACK TESTS ——————————————————————
    // When no fetched ticket connects to the anchor, the Paris leg is sought the day before on
    // the way out and the day after on the way back, with no time bound: any flight that day
    // connects, possibly through a night in Madrid.

    private static IReadOnlyList<PriceQuery> Overnight(
        Ticket[] fetched, BaggageOption baggage = BaggageOption.CabinOnly, LegPricing parisSide = LegPricing.OneWays) =>
        NewPlanner().OvernightQueries(
            Search(December(1, 3), [19], baggage: baggage), ViaMadridAnchoredOnLima(parisSide), fetched, bestKnownPrice: null);

    /// <summary>Paris→Madrid on the 2nd, landing two hours after <paramref name="leavesParis"/>.</summary>
    private static Ticket ToMadridOnTheSecond(int leavesParis) =>
        Flights.Ticket(100m, Pivot, Flights.Journey("CDG", "MAD", Day(2, leavesParis), duration: 2));

    [Fact]
    public void OvernightQueries_WithNothingConnectingTheAnchor_QueriesTheDayBeforeAndTheDayAfter()
    {
        // Arrange & Act — the anchor leaves Madrid on the 2nd and lands back on the 20th.
        IReadOnlyList<PriceQuery> queries = Overnight([AnchorOnTheSecond()]);

        // Assert — the 1st, not the 3rd; the 21st, not the 19th; and no time bound.
        queries.Should().BeEquivalentTo(new[]
        {
            OneWayQuery("CDG", "MAD", 1),
            OneWayQuery("MAD", "CDG", 21),
        });
    }

    [Fact]
    public void OvernightQueries_WithAFetchedTicketConnectingTheAnchor_SkipsThatDirection()
    {
        // Arrange — Paris→Madrid lands at 09:00, three hours before the 12:00 departure.
        Ticket[] fetched = [AnchorOnTheSecond(), ToMadridOnTheSecond(leavesParis: 7)];

        // Act
        IReadOnlyList<PriceQuery> queries = Overnight(fetched);

        // Assert
        queries.Should().BeEquivalentTo(new[] { OneWayQuery("MAD", "CDG", 21) });
    }

    [Fact]
    public void OvernightQueries_WithTheDayBeforeOutsideTheDepartureWindow_SkipsTheWayOut()
    {
        // Arrange & Act — leaving Madrid on the 1st at 01:00, the day before is in November.
        IReadOnlyList<PriceQuery> queries = Overnight([Anchor(Day(1, 1), Day(20, 2))]);

        // Assert
        queries.Should().BeEquivalentTo(new[] { OneWayQuery("MAD", "CDG", 21) });
    }

    [Fact]
    public void OvernightQueries_WithACheckedBag_CountsABaglessTicketAsConnecting()
    {
        // Arrange — a fare without a bag is still bookable, the bag bought on top: landing at
        // 07:00, five hours before the anchor, it connects even with four hours to recheck.
        // Ignoring bagless fares would query the 1st.
        Ticket[] fetched = [AnchorOnTheSecond(), ToMadridOnTheSecond(leavesParis: 5)];

        // Act
        IReadOnlyList<PriceQuery> queries = Overnight(fetched, BaggageOption.CheckedBaggages);

        // Assert
        queries.Should().BeEquivalentTo(new[] { OneWayQuery("MAD", "CDG", 21, BaggageOption.CheckedBaggages) });
    }

    [Fact]
    public void OvernightQueries_WithACheckedBag_DoesNotCountAConnectionTooShortToRecheckIt()
    {
        // Arrange — landing at 09:00: three hours, enough in cabin only, not with a bag.
        Ticket[] fetched = [AnchorOnTheSecond(), ToMadridOnTheSecond(leavesParis: 7)];

        // Act
        IReadOnlyList<PriceQuery> queries = Overnight(fetched, BaggageOption.CheckedBaggages);

        // Assert
        queries.Should().BeEquivalentTo(new[]
        {
            OneWayQuery("CDG", "MAD", 1, BaggageOption.CheckedBaggages),
            OneWayQuery("MAD", "CDG", 21, BaggageOption.CheckedBaggages),
        });
    }

    // —————————————————————— OVERNIGHT FALLBACK WITH A ROUND-TRIP PARIS SIDE ——————————————————————
    // The Paris⇄Madrid side is one round trip, which must connect to the anchor both ways: in
    // Madrid before 10:00 on the 2nd, out of Madrid after 16:00 on the 20th.

    private static IReadOnlyList<PriceQuery> OvernightWithARoundTripParisSide(params Ticket[] fetched) =>
        Overnight(fetched, parisSide: LegPricing.RoundTrip);

    /// <summary>Paris⇄Madrid, leaving Paris on <paramref name="outDay"/> and Madrid on the 20th.</summary>
    private static Ticket ParisRoundTrip(int outDay, int leavesParis, int leavesMadrid) =>
        Flights.Ticket(150m, Pivot,
            Flights.Journey("CDG", "MAD", Day(outDay, leavesParis), duration: 2),
            Flights.Journey("MAD", "CDG", Day(20, leavesMadrid), duration: 2));

    /// <summary>Lands in Madrid at 09:00, leaves at 18:00: connects both ways.</summary>
    private static Ticket ConnectingBothWays => ParisRoundTrip(2, leavesParis: 7, leavesMadrid: 18);

    /// <summary>Lands at 09:00, but leaves Madrid at 10:00, before the anchor is back.</summary>
    private static Ticket ConnectingOnTheWayOutOnly => ParisRoundTrip(2, leavesParis: 7, leavesMadrid: 10);

    /// <summary>Leaves Madrid at 18:00, but lands at 13:00, after the anchor has left.</summary>
    private static Ticket ConnectingOnTheWayBackOnly => ParisRoundTrip(2, leavesParis: 11, leavesMadrid: 18);

    private static PriceQuery RoundTripQuery(int outDay, int backDay) =>
        new(new Route("CDG", "MAD"), TripType.RoundTrip,
            DateRange.Unique(new DateOnly(2026, 12, outDay)), DateRange.Unique(new DateOnly(2026, 12, backDay)),
            BaggageOption.CabinOnly);

    /// <summary>The way out kept on the anchor's day and bounded, the way back the day after.</summary>
    private static PriceQuery KeepingTheWayOut => RoundTripQuery(2, 21) with { ArriveBefore = new TimeOnly(10, 0) };

    /// <summary>The way out the day before, the way back kept on the anchor's day and bounded.</summary>
    private static PriceQuery KeepingTheWayBack => RoundTripQuery(1, 20) with { ReturnDepartAfter = new TimeOnly(16, 0) };

    [Fact]
    public void OvernightQueries_WithNoParisRoundTrip_ShiftsBothWaysUnbounded()
    {
        // Arrange & Act
        IReadOnlyList<PriceQuery> queries = OvernightWithARoundTripParisSide(AnchorOnTheSecond());

        // Assert
        queries.Should().BeEquivalentTo(new[] { RoundTripQuery(1, 21) });
    }

    [Fact]
    public void OvernightQueries_WithAParisRoundTripConnectingBothWays_QueriesNothing()
    {
        // Arrange & Act
        IReadOnlyList<PriceQuery> queries = OvernightWithARoundTripParisSide(AnchorOnTheSecond(), ConnectingBothWays);

        // Assert
        queries.Should().BeEmpty();
    }

    [Fact]
    public void OvernightQueries_WithAParisRoundTripConnectingTheWayOutOnly_KeepsTheWayOutAndShiftsTheWayBack()
    {
        // Arrange & Act
        IReadOnlyList<PriceQuery> queries = OvernightWithARoundTripParisSide(AnchorOnTheSecond(), ConnectingOnTheWayOutOnly);

        // Assert
        queries.Should().BeEquivalentTo(new[] { KeepingTheWayOut });
    }

    [Fact]
    public void OvernightQueries_WithAParisRoundTripConnectingTheWayBackOnly_ShiftsTheWayOutAndKeepsTheWayBack()
    {
        // Arrange & Act
        IReadOnlyList<PriceQuery> queries = OvernightWithARoundTripParisSide(AnchorOnTheSecond(), ConnectingOnTheWayBackOnly);

        // Assert
        queries.Should().BeEquivalentTo(new[] { KeepingTheWayBack });
    }

    [Fact]
    public void OvernightQueries_WithTwoParisRoundTripsEachConnectingOneWay_QueriesBothShifts()
    {
        // Arrange — no single round trip connects both ways, so no offer can be composed from
        // them: finding the second one must not stop the search the first one started.
        Ticket[] fetched = [AnchorOnTheSecond(), ConnectingOnTheWayOutOnly, ConnectingOnTheWayBackOnly];

        // Act
        IReadOnlyList<PriceQuery> queries = OvernightWithARoundTripParisSide(fetched);

        // Assert
        queries.Should().BeEquivalentTo(new[] { KeepingTheWayOut, KeepingTheWayBack });
    }

    [Fact]
    public void OvernightQueries_WithARoundTripParisSideAndTheDayBeforeOutsideTheWindow_QueriesNothing()
    {
        // Arrange & Act — leaving Madrid on the 1st at 01:00, the day before is in November.
        IReadOnlyList<PriceQuery> queries = OvernightWithARoundTripParisSide(Anchor(Day(1, 1), Day(20, 2)));

        // Assert
        queries.Should().BeEmpty();
    }

    // —————————————————————— PROFILE FRESHNESS TESTS ——————————————————————
    // The planner keeps hub profiles for thirty days (see NewPlanner).

    /// <summary>Madrid probed at <paramref name="probedAt"/>, with the floors given, on the dates of <see cref="Request"/>.</summary>
    private static HubProfile MadridProbedAt(DateTimeOffset probedAt, decimal oneWays = 210m, decimal roundTrip = 620m) => new(
        new AirportCode("MAD"), new HashSet<CityCode> { new("PAR") }, new AirportCode("LIM"),
        ProbedOutbound, ProbedReturn,
        new LegProfile(new Money(oneWays, Pivot), null, Journeys: 4, Days: 1),
        new LegProfile(null, new Money(roundTrip, Pivot), Journeys: 1, Days: 1),
        probedAt);

    private static PartitionSelection SelectFrom(params HubProfile[] profiles) =>
        NewPlanner().SelectPartitions(Request(Pivot, "CDG"), [new AirportCode("MAD")], profiles, new Money(1100m, Pivot));

    [Fact]
    public void SelectPartitions_WithAProfileProbedExactlyThirtyDaysAgo_ReusesIt()
    {
        // Arrange & Act
        PartitionSelection selection = SelectFrom(MadridProbedAt(Now - TimeSpan.FromDays(30)));

        // Assert
        selection.Retained.Should().ContainSingle().Which.Floor.Should().Be(new Money(830m, Pivot));
        selection.ToProbe.Should().BeEmpty();
    }

    [Fact]
    public void SelectPartitions_WithAProfileProbedLongerAgo_AsksToProbeTheHubAgain()
    {
        // Arrange & Act — one tick past the thirty days.
        PartitionSelection selection = SelectFrom(MadridProbedAt(Now - TimeSpan.FromDays(30) - TimeSpan.FromTicks(1)));

        // Assert
        selection.Retained.Should().BeEmpty();
        selection.ToProbe.Should().Equal([new AirportCode("MAD")]);
    }

    [Fact]
    public void SelectPartitions_WithTwoFreshProfilesOfTheSameHub_UsesTheNewest()
    {
        // Arrange — yesterday's at 210 + 620, an hour ago's at 100 + 300: the newest measure wins,
        // whichever is cheaper. Given the newest last, so that keeping the first one fails too.
        HubProfile yesterday = MadridProbedAt(Yesterday);
        HubProfile anHourAgo = MadridProbedAt(Now.AddHours(-1), oneWays: 100m, roundTrip: 300m);

        // Act
        PartitionSelection selection = SelectFrom(yesterday, anHourAgo);

        // Assert
        selection.Retained.Should().ContainSingle().Which.Floor.Should().Be(new Money(400m, Pivot));
    }

    // —————————————————————— DIRECT QUERIES TESTS ——————————————————————

    private static PriceQuery DirectTrip(string origin, int leavesOn, int comesBackOn) =>
        new(new Route(origin, "LIM"), TripType.RoundTrip,
            DateRange.Unique(new DateOnly(2026, 12, leavesOn)), DateRange.Unique(new DateOnly(2026, 12, comesBackOn)),
            BaggageOption.CabinOnly);

    [Fact]
    public void DirectQueries_AsksForEachRequestedTripOnly()
    {
        // Arrange — leaving between the 1st and the 3rd for 19 nights: three trips. The two date
        // envelopes, 1st-3rd and 20th-22nd, would ask Google for all nine pairs.
        SearchRequest request = Search(December(1, 3), [19]);

        // Act
        IReadOnlyList<PriceQuery> queries = Planner.DirectQueries(request);

        // Assert
        queries.Should().BeEquivalentTo(new[]
        {
            DirectTrip("CDG", 1, 20),
            DirectTrip("CDG", 2, 21),
            DirectTrip("CDG", 3, 22),
        });
    }

    [Fact]
    public void DirectQueries_SkipsTheTripsTheRequestRefuses()
    {
        // Arrange — from Roissy or Orly, never leaving on a Tuesday: the 1st is one, so only the
        // 2nd and the 3rd remain, from each airport.
        var request = new SearchRequest(
            [new AirportCode("CDG"), new AirportCode("ORY")],
            new AirportCode("LIM"),
            December(1, 3),
            [19],
            AllDays.Where(day => day != DayOfWeek.Tuesday),
            AllDays,
            BaggageOption.CabinOnly,
            Pivot,
            Now);

        // Act
        IReadOnlyList<PriceQuery> queries = Planner.DirectQueries(request);

        // Assert
        queries.Should().BeEquivalentTo(new[]
        {
            DirectTrip("CDG", 2, 21),
            DirectTrip("CDG", 3, 22),
            DirectTrip("ORY", 2, 21),
            DirectTrip("ORY", 3, 22),
        });
    }
}
