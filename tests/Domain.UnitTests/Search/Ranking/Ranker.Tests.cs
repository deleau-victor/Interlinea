using Domain.Search.Offers;
using Domain.Search.Offers.AncillaryCosts;
using Domain.Search.Planning.Partitions;
using Domain.Search.Ranking;

namespace Domain.UnitTests.Search.Ranking;

/// <remarks>
/// Every offer here takes 30 hours in all (16 out, 14 back) with 2 stops: 300 + 60 of
/// inconvenience at 10 an hour and 30 a stop, plus 70 per self-transfer. The numbers are
/// chosen so that no plausible faulty score lands on the expected one: swapping the stop and
/// self-transfer weights gives 970, pricing the tickets without the ancillary cost 850,
/// counting only the way out 790.
/// </remarks>
public sealed class RankerTests
{
    private static readonly Ranker Ranker = new(new RankingWeights(PerHour: 10m, PerStop: 30m, PerSelfTransfer: 70m, EUR));

    private static readonly DateTimeOffset Out = Flights.Outbound;
    private static readonly DateTimeOffset Back = Flights.Inbound;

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
        // Arrange — 120 + 300 of tickets and an 80 hotel night: 500 in all.
        Offer offer = WithOneSelfTransfer(longHaulPrice: 300m, ancillary: 80m);
        offer.Stops.Should().Be(2);
        offer.SelfTransfers.Should().Be(1);
        offer.TotalCost.Should().Be(new Money(500m, EUR));

        // Act
        decimal score = Ranker.Score(offer);

        // Assert — 500 + 30 h × 10 + 2 stops × 30 + 1 self-transfer × 70.
        score.Should().Be(930m);
    }

    [Fact]
    public void Rank_OrdersByScore_FromTheBestToTheWorst()
    {
        // Arrange — scores 1200, 700 and 930, given out of order.
        Offer worst = WithOneSelfTransfer(longHaulPrice: 650m);
        Offer best = WithOneSelfTransfer(longHaulPrice: 150m);
        Offer middle = WithOneSelfTransfer(longHaulPrice: 380m);

        // Act
        IReadOnlyList<RankedOffer> ranked = Ranker.Rank([worst, best, middle]);

        // Assert
        ranked.Select(r => r.Score).Should().Equal(700m, 930m, 1200m);
        ranked.Select(r => r.Offer).Should().Equal(best, middle, worst);
    }

    [Fact]
    public void Rank_AtEqualScore_PutsTheCheaperOfferFirst()
    {
        // Arrange — 500 with a self-transfer and 570 without both score 930. The dearer one is
        // given first: a stable sort on the score alone would keep it first.
        Offer dearer = AsASingleTicket(570m);
        Offer cheaper = WithOneSelfTransfer(longHaulPrice: 380m);
        Ranker.Score(dearer).Should().Be(Ranker.Score(cheaper));

        // Act
        IReadOnlyList<RankedOffer> ranked = Ranker.Rank([dearer, cheaper]);

        // Assert
        ranked.Select(r => r.Offer).Should().Equal(cheaper, dearer);
    }

    [Fact]
    public void Score_WithWeightsInAnotherCurrency_ThrowsInvalidOperationException()
    {
        // Arrange — dollars of inconvenience added to a price in euros would rank nonsense; a
        // ranker set up in one currency and fed offers in another is a configuration error.
        var inDollars = new Ranker(new RankingWeights(PerHour: 10m, PerStop: 30m, PerSelfTransfer: 70m, USD));
        Offer inEuros = WithOneSelfTransfer(longHaulPrice: 300m);

        // Act
        Func<decimal> score = () => inDollars.Score(inEuros);

        // Assert
        score.Should().ThrowExactly<InvalidOperationException>();
    }
}
