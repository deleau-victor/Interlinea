using System.Net;
using Api.Contracts;
using Api.Jobs;
using Api.Searches;
using static Api.IntegrationTests.Orchestration.OrchestrationKit;
using static Api.IntegrationTests.Worker.WorkerKit;

namespace Api.IntegrationTests.Orchestration;

/// <remarks>
/// Ranked with the configured rules: 150 for a trip twice as long as the shortest measured,
/// 100 per stop beyond the first, 40 for a checked bag a ticket lacks. A 12-hour direct is the
/// yardstick: 24 hours each way costs 300 more, 18 hours each way 150.
/// </remarks>
public sealed class OrchestrationTests
{
    private static IReadOnlyList<JourneyDto> Direct(int day = 1) => Trip(12, 12, day);

    // —————————————————————— THE SEARCH PHASE ——————————————————————

    [Fact]
    public async Task TheFirstClaim_PutsTheSearchRunning()
    {
        // Arrange
        await using ApiFactory api = await NewSearchApiAsync();
        Guid search = await api.StartAsync(ParisToLima());
        using HttpClient worker = api.Worker();

        // Act
        await worker.ClaimAsync();

        // Assert
        (await api.StatusAsync(search)).Status.Should().Be(SearchStatus.Running);
    }

    [Fact]
    public async Task FortySightings_AreVerifiedThirty_TheBestScores_NotTheCheapest()
    {
        // Arrange — 500, 510, … 890: the even ones direct, the odd ones 24 hours out against a 12-hour
        // direct, 150 dearer in score (a results page shows the way out alone). The 30 best scores
        // are not the 30 cheapest prices.
        await using ApiFactory api = await NewSearchApiAsync();
        Guid search = await api.StartAsync(ParisToLima());
        SightingDto[] sightings = [.. Enumerable.Range(0, 40).Select(i =>
            Sighting(500m + (10m * i), i % 2 == 0 ? Direct() : Trip(24, 24)))];
        decimal[] best = [.. Enumerable.Range(0, 40)
            .Select(i => (Price: 500m + (10m * i), Score: 500m + (10m * i) + (i % 2 == 0 ? 0m : 150m)))
            .OrderBy(s => s.Score).ThenBy(s => s.Price).Take(30).Select(s => s.Price)];
        best.Should().NotBeEquivalentTo(sightings.Select(s => s.Price.Amount).Order().Take(30));
        using HttpClient worker = api.Worker();
        ClaimedJobDto page = await worker.ClaimAsync();

        // Act
        await worker.ReportAsync(page, page.Done(sightings));

        // Assert
        List<JobEntity> verifications = await api.VerificationsOfAsync(search);
        verifications.Select(PriceOf).Should().BeEquivalentTo(best);
        verifications.Should().AllSatisfy(job => job.SightingId.Should().NotBeNull());
        SearchStatusDto status = await api.StatusAsync(search);
        (status.Status, status.Phase).Should().Be((SearchStatus.Running, SearchPhase.Verify));
    }

    [Fact]
    public async Task TwelveSightings_AreAllVerified()
    {
        // Arrange
        await using ApiFactory api = await NewSearchApiAsync();
        Guid search = await api.StartAsync(ParisToLima());
        SightingDto[] sightings = [.. Enumerable.Range(0, 12).Select(i => Sighting(600m + i, Direct()))];
        using HttpClient worker = api.Worker();
        ClaimedJobDto page = await worker.ClaimAsync();

        // Act
        await worker.ReportAsync(page, page.Done(sightings));

        // Assert
        (await api.VerificationsOfAsync(search)).Should().HaveCount(12);
    }

    [Fact]
    public async Task NoFlightOnAnyPage_CompletesTheSearch_WithoutOffers()
    {
        // Arrange — two days, Google lists nothing on either: an answer, not a failure.
        await using ApiFactory api = await NewSearchApiAsync();
        Guid search = await api.StartAsync(ParisToLima(days: 2));

        // Act
        await api.DrainAsync(job => job.Done());

        // Assert
        SearchStatusDto status = await api.StatusAsync(search);
        status.Status.Should().Be(SearchStatus.Completed);
        status.Offers.Should().BeEmpty();
        (await api.VerificationsOfAsync(search)).Should().BeEmpty();
    }

    [Fact]
    public async Task EveryPageAbandoned_FailsTheSearch()
    {
        // Arrange — nothing could be measured: not the same as "no flight".
        await using ApiFactory api = await NewSearchApiAsync();
        Guid search = await api.StartAsync(ParisToLima(days: 2));

        // Act
        await api.DrainAsync(job => job.Failed());

        // Assert
        (await api.StatusAsync(search)).Status.Should().Be(SearchStatus.Failed);
    }

    [Fact]
    public async Task ASelfTransfer_IsNeverVerified_EvenTheCheapest()
    {
        // Arrange — Google's own assembly of two tickets at 500, a single ticket at 700: this
        // slice composes single tickets only.
        await using ApiFactory api = await NewSearchApiAsync();
        Guid search = await api.StartAsync(ParisToLima());
        using HttpClient worker = api.Worker();
        ClaimedJobDto page = await worker.ClaimAsync();

        // Act
        await worker.ReportAsync(page, page.Done(SelfTransfer(500m, Trip(12, 12, hour: 8)), Sighting(700m, Direct())));

        // Assert
        (await api.VerificationsOfAsync(search)).Select(PriceOf).Should().Equal(700m);
    }

    [Fact]
    public async Task OnlySelfTransfers_CompleteTheSearch_WithoutOffers()
    {
        // Arrange — nothing left to verify: the search ends here, it does not wait in a phase
        // that no job will ever move on.
        await using ApiFactory api = await NewSearchApiAsync();
        Guid search = await api.StartAsync(ParisToLima());
        using HttpClient worker = api.Worker();
        ClaimedJobDto page = await worker.ClaimAsync();

        // Act
        await worker.ReportAsync(page, page.Done(SelfTransfer(500m, Trip(12, 12, hour: 8)), SelfTransfer(600m, Direct())));

        // Assert
        SearchStatusDto status = await api.StatusAsync(search);
        status.Status.Should().Be(SearchStatus.Completed);
        status.Offers.Should().BeEmpty();
        (await api.VerificationsOfAsync(search)).Should().BeEmpty();
    }

    [Fact]
    public async Task OnePageAbandoned_TheOthersAreStillVerified()
    {
        // Arrange — the 1st of December could not be read, the 2nd could.
        await using ApiFactory api = await NewSearchApiAsync();
        Guid search = await api.StartAsync(ParisToLima(days: 2));
        using HttpClient worker = api.Worker();
        ClaimedJobDto first = await worker.ClaimAsync();
        ClaimedJobDto second = await worker.ClaimAsync();

        // Act
        HttpResponseMessage failed = await worker.ReportAsync(first, first.Failed());
        HttpResponseMessage read = await worker.ReportAsync(second, second.Done(Sighting(700m, Direct(day: 2))));

        // Assert
        (failed.StatusCode, read.StatusCode).Should().Be((HttpStatusCode.NoContent, HttpStatusCode.NoContent), await read.Content.ReadAsStringAsync(Cancellation));
        (await api.VerificationsOfAsync(search)).Select(PriceOf).Should().Equal(700m);
        (await api.StatusAsync(search)).Phase.Should().Be(SearchPhase.Verify);
    }

    [Fact]
    public async Task TwoPagesAnsweredAtOnce_QueueTheVerificationsOnce()
    {
        // Arrange — the last two pages of the phase come back at the same moment.
        await using ApiFactory api = await NewSearchApiAsync();
        Guid search = await api.StartAsync(ParisToLima(days: 2));
        using HttpClient worker = api.Worker();
        ClaimedJobDto first = await worker.ClaimAsync();
        ClaimedJobDto second = await worker.ClaimAsync();
        using HttpClient other = api.Worker();

        // Act
        HttpResponseMessage[] answers = await Task.WhenAll(
            worker.ReportAsync(first, first.Done(Sighting(700m, Direct(day: 1)), Sighting(710m, Direct(day: 1)))),
            other.ReportAsync(second, second.Done(Sighting(720m, Direct(day: 2)), Sighting(730m, Direct(day: 2)))));

        // Assert
        answers.Should().AllSatisfy(answer => answer.StatusCode.Should().Be(HttpStatusCode.NoContent));
        (await api.VerificationsOfAsync(search)).Select(PriceOf).Should().BeEquivalentTo([700m, 710m, 720m, 730m]);
    }

    // —————————————————————— THE VERIFY PHASE ——————————————————————

    [Fact]
    public async Task VerifiedTickets_BecomeOffers_RankedByScore_NotByPrice()
    {
        // Arrange — direct at 900 (900); through Madrid both ways in 12 hours at 820, one stop
        // paid (920); 24 hours each way at 700 (1000). By price, the order would be reversed.
        await using ApiFactory api = await NewSearchApiAsync();
        Guid search = await api.StartAsync(ParisToLima());
        SightingDto[] sightings = [Sighting(700m, Trip(24, 24, hour: 8)), Sighting(820m, Trip(12, 12, viaMadrid: true, hour: 9)), Sighting(900m, Direct())];

        // Act
        await api.DrainAsync(Reading(sightings));

        // Assert
        SearchStatusDto status = await api.StatusAsync(search);
        status.Status.Should().Be(SearchStatus.Completed);
        status.Offers.Select(offer => (offer.Rank, offer.Score, offer.TotalCost.Amount))
            .Should().Equal((1, 900m, 900m), (2, 920m, 820m), (3, 1000m, 700m));
        status.Offers[0].Tickets.Single().BookingLink.Should().Be(new Uri("https://www.airfrance.fr/"));
    }

    [Fact]
    public async Task AShortDirectNotVerified_IsStillTheYardstick()
    {
        // Arrange — a 12-hour direct at 2000 ranks last and is not verified (top 2); the two
        // verified offers take 18 hours out: 75 more each, against the direct. The way back of
        // all three is 18 hours: no sighting shows it, so the offers are their own yardstick there.
        await using ApiFactory api = await NewSearchApiAsync(verifyTopN: 2);
        Guid search = await api.StartAsync(ParisToLima());
        SightingDto[] sightings = [Sighting(2000m, Direct()), Sighting(600m, Trip(18, 18, hour: 8)), Sighting(700m, Trip(18, 18, hour: 9))];

        // Act
        await api.DrainAsync(Reading(sightings));

        // Assert — weighed against each other alone, they would score 600 and 700.
        (await api.StatusAsync(search)).Offers.Select(offer => offer.Score).Should().Equal(675m, 775m);
    }

    [Fact]
    public async Task AShortSelfTransfer_IsNotTheYardstick()
    {
        // Arrange — the same 12-hour direct as above, but Google's assembly of two tickets: single
        // tickets are weighed against single tickets. Taken as the yardstick, it would make the
        // two 18-hour offers score 675 and 775.
        await using ApiFactory api = await NewSearchApiAsync();
        Guid search = await api.StartAsync(ParisToLima());
        SightingDto[] sightings = [SelfTransfer(2000m, Direct()), Sighting(600m, Trip(18, 18, hour: 8)), Sighting(700m, Trip(18, 18, hour: 9))];

        // Act
        await api.DrainAsync(Reading(sightings));

        // Assert
        (await api.StatusAsync(search)).Offers.Select(offer => offer.Score).Should().Equal(600m, 700m);
    }

    [Fact]
    public async Task OneVerificationAbandoned_TheOthersStillMakeOffers()
    {
        // Arrange — the panel of the 700 could not be read.
        await using ApiFactory api = await NewSearchApiAsync();
        Guid search = await api.StartAsync(ParisToLima());
        SightingDto[] sightings = [Sighting(700m, Direct()), Sighting(800m, Trip(12, 12, hour: 11))];
        Func<ClaimedJobDto, ResultRequest> read = Reading(sightings);

        // Act
        await api.DrainAsync(job => job.Kind == JobKind.Verify && job.Sighting!.Price.Amount == 700m ? job.Failed() : read(job));

        // Assert
        SearchStatusDto status = await api.StatusAsync(search);
        status.Status.Should().Be(SearchStatus.Completed);
        status.Offers.Select(offer => offer.TotalCost.Amount).Should().Equal(800m);
    }

    [Fact]
    public async Task EveryVerificationAbandoned_FailsTheSearch()
    {
        // Arrange
        await using ApiFactory api = await NewSearchApiAsync();
        Guid search = await api.StartAsync(ParisToLima());
        Func<ClaimedJobDto, ResultRequest> read = Reading([Sighting(700m, Direct()), Sighting(800m, Trip(12, 12, hour: 11))]);

        // Act
        await api.DrainAsync(job => job.Kind == JobKind.Verify ? job.Failed() : read(job));

        // Assert
        (await api.StatusAsync(search)).Status.Should().Be(SearchStatus.Failed);
    }

    [Fact]
    public async Task WithACheckedBag_ATicketWithoutOne_PaysTheEstimatedFee()
    {
        // Arrange — 900 without a bag (940 with the fee) against 930 with one included.
        await using ApiFactory api = await NewSearchApiAsync();
        Guid search = await api.StartAsync(ParisToLima(baggage: BaggageOption.CheckedBaggages));
        SightingDto withoutBag = Sighting(900m, Direct());
        SightingDto withBag = Sighting(930m, Trip(12, 12, hour: 14));

        // Act
        await api.DrainAsync(Reading([withoutBag, withBag],
            sighting => TicketFor(sighting, sighting.Price.Amount, checkedBagIncluded: sighting.Price.Amount == 930m)));

        // Assert
        SearchStatusDto status = await api.StatusAsync(search);
        status.Offers.Select(offer => offer.TotalCost.Amount).Should().Equal(930m, 940m);
        status.Offers[1].AncillaryCosts.Select(cost => cost.Amount).Should().Equal(new MoneyDto(40m, "EUR"));
    }

    [Fact]
    public async Task ASearchInDollars_IsRankedWithTheWeightsConverted()
    {
        // Arrange — at the sample's 1.09164074, 150 euros make 163.75 dollars: 24 hours each way
        // costs twice that.
        await using ApiFactory api = await NewSearchApiAsync();
        Guid search = await api.StartAsync(ParisToLima(currency: "USD"));
        SightingDto[] sightings = [Sighting(900m, Direct(), "USD"), Sighting(700m, Trip(24, 24, hour: 8), "USD")];

        // Act
        await api.DrainAsync(Reading(sightings));

        // Assert
        SearchStatusDto status = await api.StatusAsync(search);
        status.Offers.Select(offer => offer.Score).Should().Equal(900m, 1027.50m);
        status.Offers.Should().AllSatisfy(offer => offer.TotalCost.Currency.Should().Be("USD"));
    }

    [Fact]
    public async Task ASearchInDollars_PostedBeforeTheRatesArrive_WaitsForThem()
    {
        // Arrange — the rates server takes 3 seconds; the Api has just started and has none yet.
        await using ApiFactory api = await NewSearchApiAsync(ratesDelay: TimeSpan.FromSeconds(3));

        // Act
        HttpResponseMessage response = await api.PostSearchAsync(ParisToLima(currency: "USD"));

        // Assert — accepted: "no rate to the dollar" would only mean "not fetched yet".
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task ASearchInACurrencyWithoutRate_IsRefusedAtOnce()
    {
        // Arrange
        await using ApiFactory api = await NewSearchApiAsync();

        // Act
        HttpResponseMessage response = await api.PostSearchAsync(ParisToLima(currency: "ZZZ"));

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync(Cancellation)).Should().Contain("ZZZ");
    }
}
