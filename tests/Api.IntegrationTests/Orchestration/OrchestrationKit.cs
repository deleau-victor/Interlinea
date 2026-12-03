using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Api.Contracts;
using Api.Jobs;
using Api.Searches;
using Domain.Fares;
using Microsoft.EntityFrameworkCore;
using static Api.IntegrationTests.Worker.WorkerKit;

namespace Api.IntegrationTests.Orchestration;

/// <summary>
/// A whole search, driven through the real routes: the traveller posts it, a test client plays
/// the worker. Paris to Lima, leaving on the 1st of December 2027 (and the 2nd when asked), back
/// 19 days later.
/// </summary>
internal static class OrchestrationKit
{
    private static readonly TimeSpan Paris = TimeSpan.FromHours(1);
    private static readonly TimeSpan Lima = TimeSpan.FromHours(-5);

    /// <summary>A claim answers at once on an empty queue; a single failure abandons a job.</summary>
    public static async Task<ApiFactory> NewSearchApiAsync(int verifyTopN = 30, TimeSpan ratesDelay = default) =>
        (await ApiFactory.GetAsync()).WithOwnDatabase(new Dictionary<string, string>
        {
            ["Jobs:LeaseDuration"] = "00:02:00",
            ["Jobs:ClaimWait"] = "00:00:00",
            ["Jobs:MaxAttempts"] = "1",
            ["Jobs:MinClaimInterval"] = "00:00:00",
            ["SearchRules:VerifyTopN"] = verifyTopN.ToString(System.Globalization.CultureInfo.InvariantCulture),
        }, ratesDelay);

    public static SearchCriteriaDto ParisToLima(int days = 1, string currency = "EUR", BaggageOption baggage = BaggageOption.CabinOnly) => new(
        ["CDG"], "LIM", new DateOnly(2027, 12, 1), new DateOnly(2027, 12, days), [19],
        Enum.GetValues<DayOfWeek>(), Enum.GetValues<DayOfWeek>(), baggage, currency);

    public static async Task<HttpResponseMessage> PostSearchAsync(this ApiFactory api, SearchCriteriaDto criteria)
    {
        using HttpClient user = api.CreateClient(ApiFactory.UserToken);
        return await user.PostAsJsonAsync(new Uri("/searches", UriKind.Relative), criteria, ContractJson.Options, Cancellation);
    }

    public static async Task<Guid> StartAsync(this ApiFactory api, SearchCriteriaDto criteria)
    {
        HttpResponseMessage response = await api.PostSearchAsync(criteria);
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        return (await response.Content.ReadFromJsonAsync<SearchStartedDto>(ContractJson.Options, Cancellation))!.Id;
    }

    public static async Task<SearchStatusDto> StatusAsync(this ApiFactory api, Guid search)
    {
        using HttpClient user = api.CreateClient(ApiFactory.UserToken);
        return (await user.GetFromJsonAsync<SearchStatusDto>(new Uri($"/searches/{search}", UriKind.Relative), ContractJson.Options, Cancellation))!;
    }

    // —————————————————————— FLIGHTS ——————————————————————

    /// <summary>Each airport's offset in December: every flight shows its airports' own clocks, as Google does.</summary>
    private static readonly Dictionary<string, TimeSpan> Offsets = new()
    {
        ["CDG"] = TimeSpan.FromHours(1),
        ["MAD"] = TimeSpan.FromHours(1),
        ["LIM"] = TimeSpan.FromHours(-5),
    };

    private static Segment Leg(string from, string to, DateTimeOffset leaves, double hours) =>
        Flights.Flight(from, to, leaves.ToOffset(Offsets[from]), leaves.AddHours(hours).ToOffset(Offsets[to]));

    /// <summary>
    /// The trips the sightings of the tests showed, by their way out: a results page shows the way
    /// out alone, and the fake booking panel gives it back whole. Within this kit a way out always
    /// comes back the same way, so one key holds one trip.
    /// </summary>
    private static readonly ConcurrentDictionary<string, IReadOnlyList<JourneyDto>> Trips = new();

    private static string KeyOf(JourneyDto outbound) => ContractJson.Serialize(outbound);

    /// <summary>
    /// Leaving Paris at <paramref name="hour"/> on <paramref name="day"/> December 2027, leaving Lima at
    /// the same hour 19 days later. Direct, or through Madrid each way: 2 hours to Madrid, 2 on the
    /// ground, the rest across. A flight is its carrier, route and departure time: two trips of one
    /// test leave at different hours, or they are the same flights sold twice.
    /// </summary>
    public static IReadOnlyList<JourneyDto> Trip(double outHours, double backHours, int day = 1, bool viaMadrid = false, int hour = 10)
    {
        var leaves = new DateTimeOffset(2027, 12, day, hour, 0, 0, Paris);
        var comesBack = new DateTimeOffset(2027, 12, day + 19, hour, 0, 0, Lima);
        Journey outbound = viaMadrid
            ? new Journey(Leg("CDG", "MAD", leaves, 2), Leg("MAD", "LIM", leaves.AddHours(4), outHours - 4))
            : new Journey(Leg("CDG", "LIM", leaves, outHours));
        Journey back = viaMadrid
            ? new Journey(Leg("LIM", "MAD", comesBack, backHours - 4), Leg("MAD", "CDG", comesBack.AddHours(backHours - 2), 2))
            : new Journey(Leg("LIM", "CDG", comesBack, backHours));
        return [JourneyDto.Of(outbound), JourneyDto.Of(back)];
    }

    /// <summary>The price a results page shows for <paramref name="trip"/>: its way out alone, priced for the round trip.</summary>
    public static SightingDto Sighting(decimal price, IReadOnlyList<JourneyDto> trip, string currency = "EUR")
    {
        Trips[KeyOf(trip[0])] = trip;
        return new SightingDto([trip[0]], new MoneyDto(price, currency));
    }

    /// <summary>A trip Google put together from several tickets, itself: "Self transfer".</summary>
    public static SightingDto SelfTransfer(decimal price, IReadOnlyList<JourneyDto> trip) =>
        Sighting(price, trip) with { SelfTransfer = true };

    /// <summary>The verified price of the round trip a sighting showed the way out of.</summary>
    public static TicketDto TicketFor(SightingDto sighting, decimal price, bool checkedBagIncluded = false) =>
        new(Trips[KeyOf(sighting.Journeys[0])], new MoneyDto(price, sighting.Price.Currency), "Air France", SellerKind.Carrier,
            checkedBagIncluded, new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero), new Uri("https://www.airfrance.fr/"));

    // —————————————————————— THE WORKER ——————————————————————

    public static async Task<ClaimedJobDto?> ClaimOrNothingAsync(this HttpClient worker)
    {
        HttpResponseMessage response = await worker.PostAsync(Claim, new ClaimRequest(WorkerContract.Version));
        return response.StatusCode == HttpStatusCode.NoContent
            ? null
            : (await response.Content.ReadFromJsonAsync<ClaimedJobDto>(ContractJson.Options, Cancellation))!;
    }

    /// <summary>Claims every job the queue holds, one at a time, and answers each with <paramref name="answer"/>.</summary>
    public static async Task<List<ClaimedJobDto>> DrainAsync(this ApiFactory api, Func<ClaimedJobDto, ResultRequest> answer)
    {
        using HttpClient worker = api.Worker();
        var claimed = new List<ClaimedJobDto>();
        while (await worker.ClaimOrNothingAsync() is { } job)
        {
            // No search here holds a hundred jobs: past that, the queue refills itself and the
            // test must fail, not run forever.
            claimed.Should().HaveCountLessThan(100, "the queue must empty: a phase that queues itself again never ends");
            claimed.Add(job);
            (await worker.ReportAsync(job, answer(job))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        return claimed;
    }

    /// <summary>
    /// Every results page shows <paramref name="sightings"/>; every booking panel the ticket
    /// <paramref name="verified"/> gives for its sighting, by default at the displayed price.
    /// </summary>
    public static Func<ClaimedJobDto, ResultRequest> Reading(IReadOnlyList<SightingDto> sightings, Func<SightingDto, TicketDto>? verified = null)
    {
        Func<SightingDto, TicketDto> panel = verified ?? (sighting => TicketFor(sighting, sighting.Price.Amount));
        return job => job.Kind == JobKind.Search ? job.Done([.. sightings]) : job.Verified(panel(job.Sighting!));
    }

    public static Task<List<JobEntity>> VerificationsOfAsync(this ApiFactory api, Guid search) =>
        api.InDbAsync(db => db.Jobs.AsNoTracking().Where(job => job.SearchId == search && job.Kind == JobKind.Verify).ToListAsync(Cancellation));

    public static decimal PriceOf(JobEntity verification) => ContractJson.Deserialize<SightingDto>(verification.Payload).Price.Amount;
}
