using Domain.Search.Offers;
using Domain.Search.Offers.AncillaryCosts;
using Domain.Search.Planning;
using Domain.Search.Planning.Partitions;
using Domain.Search.Ranking;

namespace Domain.UnitTests.Search.Ranking;

/// <remarks>
/// Every offer here takes 16 hours out and 14 back with 2 stops, one of them free. Weighed
/// against shortest trips of 12 hours out and 10 back, at 150 for a doubled duration: 50 out
/// and 60 back, plus 30 for the second stop and 70 per self-transfer. The numbers are chosen so
/// that no plausible faulty score lands on the expected one: swapping the two references gives
/// 715, charging every stop 740, freeing the first stop of each direction 680, pricing the
/// tickets without the ancillary cost 630, weighing the way out only 650.
/// </remarks>
public sealed class RankerTests
{
    private static readonly Ranker Ranker = new(new RankingWeights(PerDoubledDuration: 150m, PerStop: 30m, PerSelfTransfer: 70m, EUR));

    private static readonly DateTimeOffset Out = Flights.Outbound;
    private static readonly DateTimeOffset Back = Flights.Inbound;

    private static TimeSpan Hours(double hours) => TimeSpan.FromHours(hours);

    /// <summary>The offers' own durations: weighed against it, they owe nothing for their time.</summary>
    private static readonly ReferenceDurations TheirOwn = new(Hours(16), Hours(14));

    /// <summary>Lima→Madrid in 10 hours, 2 hours in Madrid, Madrid→Paris in 2: one journey, one protected stop.</summary>
    private static Journey HomeThroughMadrid() =>
        new(Flights.Flight("LIM", "MAD", Back, duration: 10), Flights.Flight("MAD", "CDG", Back.AddHours(12), duration: 2));

    /// <summary>
    /// Paris→Madrid on one ticket, 3 hours in Madrid, then a second ticket to Lima and home:
    /// one self-transfer on the way out, one protected stop on the way back.
    /// </summary>
    private static Offer WithOneSelfTransfer(decimal longHaulPrice, decimal ancillary = 0m)
    {
        Journey toMadrid = Flights.Journey("CDG", "MAD", Out, duration: 2);
        Journey toLima = Flights.Journey("MAD", "LIM", Out.AddHours(5), duration: 11);
        Journey home = HomeThroughMadrid();
        Ticket feeder = Flights.Ticket(120m, EUR, toMadrid);
        Ticket longHaul = Flights.Ticket(longHaulPrice, EUR, toLima, home);

        var offer = new Offer(
            [new OfferedTicket(feeder, []), new OfferedTicket(longHaul, [])],
            [toMadrid, toLima],
            [home],
            new Partition(new AirportCode("MAD"), LegPricing.OneWays, LegPricing.RoundTrip));

        return ancillary == 0m
            ? offer
            : offer with
            {
                AncillaryCosts = [new AncillaryCost(AncillaryKind.HotelNight, "Night at MAD", new Money(ancillary, EUR), new Money(ancillary, EUR))],
            };
    }

    /// <summary>The same journeys bought as one ticket: two protected stops, no self-transfer.</summary>
    private static Offer AsASingleTicket(decimal price)
    {
        Journey toLima = new(Flights.Flight("CDG", "MAD", Out, duration: 2), Flights.Flight("MAD", "LIM", Out.AddHours(5), duration: 11));
        Journey home = HomeThroughMadrid();
        Ticket ticket = Flights.Ticket(price, EUR, toLima, home);

        return new Offer([new OfferedTicket(ticket, [])], [toLima], [home], via: null);
    }

    [Fact]
    public void Score_IsTheTotalCostPlusEachWeightedInconvenience()
    {
        // Arrange — 120 + 300 of tickets and an 80 hotel night: 500 in all. 16 hours out against
        // a shortest of 12, 14 back against 10.
        Offer offer = WithOneSelfTransfer(longHaulPrice: 300m, ancillary: 80m);
        offer.Stops.Should().Be(2);
        offer.SelfTransfers.Should().Be(1);
        offer.TotalCost.Should().Be(new Money(500m, EUR));

        // Act
        decimal score = Ranker.Score(offer, new ReferenceDurations(Hours(12), Hours(10)));

        // Assert — 500 + 150 × 4/12 + 150 × 4/10 + 1 paid stop × 30 + 1 self-transfer × 70.
        score.Should().Be(710m);
    }

    [Fact]
    public void Score_OfAnOfferFasterThanItsReference_ThrowsArgumentException()
    {
        // Arrange — a reference of 17 hours out, when this offer flies out in 16: it was not the shortest.
        Offer offer = WithOneSelfTransfer(longHaulPrice: 300m);

        // Act
        Func<decimal> score = () => Ranker.Score(offer, new ReferenceDurations(Hours(17), Hours(14)));

        // Assert
        score.Should().ThrowExactly<ArgumentException>();
    }

    [Fact]
    public void Rank_OrdersByScore_FromTheBestToTheWorst()
    {
        // Arrange — the same journeys, so the same time and stops: 100 over the price each
        // (30 for the second stop, 70 for the self-transfer). Given out of order.
        Offer worst = WithOneSelfTransfer(longHaulPrice: 650m);
        Offer best = WithOneSelfTransfer(longHaulPrice: 150m);
        Offer middle = WithOneSelfTransfer(longHaulPrice: 380m);

        // Act
        IReadOnlyList<RankedOffer> ranked = Ranker.Rank([worst, best, middle]);

        // Assert
        ranked.Select(r => r.Score).Should().Equal(370m, 600m, 870m);
        ranked.Select(r => r.Offer).Should().Equal(best, middle, worst);
    }

    [Fact]
    public void Rank_AtEqualScore_PutsTheCheaperOfferFirst()
    {
        // Arrange — 500 with a self-transfer and 570 without both score 600. The dearer one is
        // given first: a stable sort on the score alone would keep it first.
        Offer dearer = AsASingleTicket(570m);
        Offer cheaper = WithOneSelfTransfer(longHaulPrice: 380m);
        Ranker.Score(dearer, TheirOwn).Should().Be(Ranker.Score(cheaper, TheirOwn));

        // Act
        IReadOnlyList<RankedOffer> ranked = Ranker.Rank([dearer, cheaper]);

        // Assert
        ranked.Select(r => r.Offer).Should().Equal(cheaper, dearer);
    }

    [Fact]
    public void Rank_WithAMeasuredTripShorterThanEveryOffer_WeighsThemAgainstIt()
    {
        // Arrange — the search measured 12 hours out and 10 back, on a direct that was not verified.
        Offer offer = WithOneSelfTransfer(longHaulPrice: 380m);

        // Act
        IReadOnlyList<RankedOffer> ranked = Ranker.Rank([offer], measured: new ReferenceDurations(Hours(12), Hours(10)));

        // Assert — 500 + 50 + 60 + 30 + 70; against its own durations it would score 600.
        ranked.Single().Score.Should().Be(710m);
    }

    [Fact]
    public void Rank_WithAMeasuredTripLongerThanTheOffers_KeepsTheirOwnAsTheReference()
    {
        // Arrange — 20 hours measured each way: the offers themselves are shorter.
        Offer offer = WithOneSelfTransfer(longHaulPrice: 380m);

        // Act
        IReadOnlyList<RankedOffer> ranked = Ranker.Rank([offer], measured: new ReferenceDurations(Hours(20), Hours(20)));

        // Assert
        ranked.Single().Score.Should().Be(600m);
    }

    [Fact]
    public void Score_WithWeightsInAnotherCurrency_ThrowsInvalidOperationException()
    {
        // Arrange — dollars of inconvenience added to a price in euros would rank nonsense; a
        // ranker set up in one currency and fed offers in another is a configuration error.
        var inDollars = new Ranker(new RankingWeights(PerDoubledDuration: 150m, PerStop: 30m, PerSelfTransfer: 70m, USD));
        Offer inEuros = WithOneSelfTransfer(longHaulPrice: 300m);

        // Act
        Func<decimal> score = () => inDollars.Score(inEuros, TheirOwn);

        // Assert
        score.Should().ThrowExactly<InvalidOperationException>();
    }

    // —————————————————————— PRICE SIGHTING TESTS ——————————————————————
    // A sighting is the price Google displays before any booking panel is opened. Ranking them
    // with the offer formula picks the ones worth verifying.

    /// <summary>A journey of consecutive flights, each <paramref name="hours"/> long, two hours apart.</summary>
    private static Journey Flown(DateTimeOffset leaves, string[] airports, double hours)
    {
        var flights = new List<Segment>();
        DateTimeOffset at = leaves;
        for (int i = 1; i < airports.Length; i++)
        {
            flights.Add(Flights.Flight(airports[i - 1], airports[i], at, duration: hours));
            at = at.AddHours(hours + 2);
        }

        return new Journey(flights);
    }

    private static PriceSighting Sighting(decimal price, Journey outbound, Journey back, CurrencyCode? currency = null) =>
        new([outbound, back], new Money(price, currency ?? EUR));

    private static PriceSighting OneWay(decimal price, Journey outbound) => new([outbound], new Money(price, EUR));

    [Fact]
    public void Score_OfASighting_IsItsPricePlusItsSlownessAndPaidStops()
    {
        // Arrange — out in 16 h through Madrid (7 h, 2 h on the ground, 7 h), back in 14 h direct,
        // against shortest trips of 12 h out and 10 back. A displayed price has no self-transfer: it is one ticket.
        PriceSighting sighting = Sighting(600m,
            Flown(Out, ["CDG", "MAD", "LIM"], hours: 7),
            Flown(Back, ["LIM", "CDG"], hours: 14));

        // Act
        decimal score = Ranker.Score(sighting, new ReferenceDurations(Hours(12), Hours(10)));

        // Assert — 600 + 150 × 4/12 + 150 × 4/10; its one stop is the free one. Swapping the
        // references gives 715, the way out alone 650, charging the stop 740.
        score.Should().Be(710m);
    }

    [Fact]
    public void Score_OfASighting_LeavesTheFirstStopOfTheWholeTripFree()
    {
        // Arrange — one stop out, one back, each direction at its reference: only the stops cost.
        Journey outbound = Flown(Out, ["CDG", "MAD", "LIM"], hours: 7);
        Journey back = Flown(Back, ["LIM", "MAD", "CDG"], hours: 7);
        PriceSighting sighting = Sighting(600m, outbound, back);

        // Act
        decimal score = Ranker.Score(sighting, new ReferenceDurations(Hours(16), Hours(16)));

        // Assert — the second stop is paid. Free per direction would give 600, every stop paid 660.
        score.Should().Be(630m);
    }

    [Fact]
    public void Measure_TakesTheShortestOfEachDirection_FromWhicheverSightingHasIt()
    {
        // Arrange — the shortest way out and the shortest way back are on two different sightings;
        // the shortest round trip in all is a third one (13 h + 13 h).
        PriceSighting quickOut = Sighting(900m, Flown(Out, ["CDG", "LIM"], hours: 12), Flown(Back, ["LIM", "CDG"], hours: 20));
        PriceSighting quickBack = Sighting(800m, Flown(Out, ["CDG", "LIM"], hours: 18), Flown(Back, ["LIM", "CDG"], hours: 10));
        PriceSighting quickestInAll = Sighting(700m, Flown(Out, ["CDG", "LIM"], hours: 13), Flown(Back, ["LIM", "CDG"], hours: 13));

        // Act
        ReferenceDurations? reference = Ranker.Measure([quickestInAll, quickOut, quickBack]);

        // Assert
        reference.Should().NotBeNull();
        (reference!.Outbound, reference.Inbound).Should().Be((Hours(12), Hours(10)));
    }

    [Fact]
    public void Measure_OfNoSighting_IsNull()
    {
        // Act
        ReferenceDurations? reference = Ranker.Measure([]);

        // Assert
        reference.Should().BeNull();
    }

    [Fact]
    public void RankSightings_OfOneWays_WeighsTheWayOutOnly()
    {
        // Arrange — 500 for 10 hours, 400 for 12: 400 + 150 × 2/10 = 430.
        PriceSighting quick = OneWay(500m, Flown(Out, ["CDG", "LIM"], hours: 10));
        PriceSighting slow = OneWay(400m, Flown(Out, ["CDG", "LIM"], hours: 12));

        // Act
        IReadOnlyList<PriceSighting> ranked = Ranker.RankSightings([quick, slow]);

        // Assert
        ranked.Should().Equal(slow, quick);
        Ranker.Score(slow, Ranker.Measure([quick, slow])!).Should().Be(430m);
    }

    [Fact]
    public void RankSightings_PutsTheBetterScoreFirst_NotTheCheaperPrice()
    {
        // Arrange — 600 for 16 h out and 24 back with three stops, against a direct at 650, 12 h
        // each way: the yardstick. Ranking on the price would put the long one first.
        PriceSighting longAndCheap = Sighting(600m,
            Flown(Out, ["CDG", "MAD", "BOG", "LIM"], hours: 4),
            Flown(Back, ["LIM", "BOG", "CDG"], hours: 11));
        PriceSighting direct = Sighting(650m,
            Flown(Out, ["CDG", "LIM"], hours: 12),
            Flown(Back, ["LIM", "CDG"], hours: 12));
        ReferenceDurations reference = Ranker.Measure([longAndCheap, direct])!;
        Ranker.Score(longAndCheap, reference).Should().Be(860m);
        Ranker.Score(direct, reference).Should().Be(650m);

        // Act
        IReadOnlyList<PriceSighting> ranked = Ranker.RankSightings([longAndCheap, direct]);

        // Assert
        ranked.Should().Equal(direct, longAndCheap);
    }

    [Fact]
    public void RankSightings_AtEqualScore_PutsTheCheaperFirst()
    {
        // Arrange — 750 for 10 h each way and 600 for 15, both direct: half as long again each
        // way, 75 + 75, so 750 each. The dearer is given first, so a stable sort on the score
        // alone would keep it there.
        PriceSighting dearer = Sighting(750m, Flown(Out, ["CDG", "LIM"], hours: 10), Flown(Back, ["LIM", "CDG"], hours: 10));
        PriceSighting cheaper = Sighting(600m, Flown(Out, ["CDG", "LIM"], hours: 15), Flown(Back, ["LIM", "CDG"], hours: 15));
        ReferenceDurations reference = Ranker.Measure([dearer, cheaper])!;
        Ranker.Score(dearer, reference).Should().Be(Ranker.Score(cheaper, reference));

        // Act
        IReadOnlyList<PriceSighting> ranked = Ranker.RankSightings([dearer, cheaper]);

        // Assert
        ranked.Should().Equal(cheaper, dearer);
    }

    [Fact]
    public void RankSightings_FifteenHoursOnAShortRoute_RanksBehindADearerDirect()
    {
        // Arrange — Paris–Madrid: 150 for 15 hours through Lisbon, against a 2-hour direct at 400.
        // Thirteen extra hours on a two-hour route are no detail.
        PriceSighting longWay = Sighting(150m, Flown(Out, ["CDG", "LIS", "MAD"], hours: 6.5), Flown(Back, ["MAD", "CDG"], hours: 2));
        PriceSighting direct = Sighting(400m, Flown(Out, ["CDG", "MAD"], hours: 2), Flown(Back, ["MAD", "CDG"], hours: 2));

        // Act
        IReadOnlyList<PriceSighting> ranked = Ranker.RankSightings([longWay, direct]);

        // Assert
        ranked.Should().Equal(direct, longWay);
    }

    [Fact]
    public void RankSightings_ThreeExtraHoursOnALongRoute_RankBehindADearerDirect_NoMore()
    {
        // Arrange — Paris–Lima: 750 for 16 hours each way through Madrid, against a 13-hour direct
        // at 900. Three hours over thirteen are worth the 150 saved.
        PriceSighting throughMadrid = Sighting(750m, Flown(Out, ["CDG", "MAD", "LIM"], hours: 7), Flown(Back, ["LIM", "MAD", "CDG"], hours: 7));
        PriceSighting direct = Sighting(900m, Flown(Out, ["CDG", "LIM"], hours: 13), Flown(Back, ["LIM", "CDG"], hours: 13));

        // Act
        IReadOnlyList<PriceSighting> ranked = Ranker.RankSightings([direct, throughMadrid]);

        // Assert
        ranked.Should().Equal(throughMadrid, direct);
    }

    [Fact]
    public void Score_OfASightingInAnotherCurrency_ThrowsInvalidOperationException()
    {
        // Arrange — dollars against weights in euros.
        PriceSighting inDollars = Sighting(600m, Flown(Out, ["CDG", "LIM"], hours: 12), Flown(Back, ["LIM", "CDG"], hours: 12), USD);

        // Act
        Func<decimal> score = () => Ranker.Score(inDollars, new ReferenceDurations(Hours(12), Hours(12)));

        // Assert
        score.Should().ThrowExactly<InvalidOperationException>();
    }
}
