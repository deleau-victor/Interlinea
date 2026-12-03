using System.Net;
using System.Net.Http.Json;
using System.Text;
using Api.Contracts;
using Api.Jobs;
using Api.Persistence;
using Api.Searches;
using Domain.Fares;
using Domain.Search;
using Domain.Search.Planning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.IntegrationTests.Worker;

/// <summary>
/// The worker, played by a test client, against an Api on a database of its own: the queue is
/// global, and "the oldest job" must be the oldest of the test that asks.
/// </summary>
internal static class WorkerKit
{
    public static readonly DateTimeOffset Then = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);

    public static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static Uri Route(string path) => new(path, UriKind.Relative);

    public static readonly Uri Claim = Route("/worker/jobs/claim");

    public static Uri ResultOf(Guid job) => Route($"/worker/jobs/{job}/result");

    public static Uri ProgressOf(Guid job) => Route($"/worker/jobs/{job}/progress");

    /// <summary>
    /// A two-minute lease; a claim waits one second on an empty queue; a job is abandoned at its
    /// third failure, and a failed job may be taken again at once (the delay has tests of its own).
    /// </summary>
    public static async Task<ApiFactory> NewApiAsync() =>
        (await ApiFactory.GetAsync()).WithOwnDatabase(new Dictionary<string, string>
        {
            ["Jobs:LeaseDuration"] = "00:02:00",
            ["Jobs:ClaimWait"] = "00:00:01",
            ["Jobs:MaxAttempts"] = "3",
            ["Jobs:RetryDelay"] = "00:00:00",
            ["Jobs:MinClaimInterval"] = "00:00:00",
        });

    public static HttpClient Worker(this ApiFactory api) => api.CreateClient(ApiFactory.WorkerToken);

    /// <summary>The clock the Api reads: the instants a test compares with are the Api's own.</summary>
    public static DateTimeOffset Now(this ApiFactory api) => api.Services.GetRequiredService<TimeProvider>().GetUtcNow();

    public static async Task<T> InDbAsync<T>(this ApiFactory api, Func<InterlineaDbContext, Task<T>> work)
    {
        await using AsyncServiceScope scope = api.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<InterlineaDbContext>());
    }

    public static Task<JobEntity> JobAsync(this ApiFactory api, Guid id) =>
        api.InDbAsync(db => db.Jobs.AsNoTracking().SingleAsync(job => job.Id == id, Cancellation));

    public static Task<List<SightingEntity>> SightingsOfAsync(this ApiFactory api, Guid job) =>
        api.InDbAsync(db => db.Sightings.Where(s => s.JobId == job).ToListAsync(Cancellation));

    public static Task<List<TicketEntity>> TicketsOfAsync(this ApiFactory api, Guid job) =>
        api.InDbAsync(db => db.Tickets.Where(t => t.JobId == job).ToListAsync(Cancellation));

    /// <summary>The lease of <paramref name="job"/> now ends at <paramref name="until"/>, as if time had passed.</summary>
    public static Task<int> LeaseUntilAsync(this ApiFactory api, Guid job, DateTimeOffset until) =>
        api.InDbAsync(db => db.Jobs.Where(j => j.Id == job)
            .ExecuteUpdateAsync(set => set.SetProperty(j => j.ClaimedUntil, until), Cancellation));

    // —————————————————————— DATA ——————————————————————

    /// <summary>Paris to Lima direct, 13 hours: 10:00 in Paris (+01:00), 17:00 in Lima (−05:00), 1st of December 2026.</summary>
    private static readonly Journey Out = Flights.Journey("CDG", "LIM", Flights.At("CDG", 1, 10), Flights.At("LIM", 1, 17));

    /// <summary>Lima to Paris direct, 11 hours: 10:00 in Lima, 03:00 the next morning in Paris, 19 days later.</summary>
    private static readonly Journey Back = Flights.Journey("LIM", "CDG", Flights.At("LIM", 20, 10), Flights.At("CDG", 21, 3));

    /// <summary>A price shown on a results page: the way out alone, priced for the round trip.</summary>
    public static SightingDto Sighting(decimal price, CurrencyCode? currency = null) =>
        SightingDto.Of(new PriceSighting([Out], new Money(price, currency ?? EUR)));

    public static TicketDto TicketAt(decimal price, CurrencyCode? currency = null) =>
        TicketDto.Of(Flights.Ticket(price, currency ?? EUR, Out, Back));

    /// <summary>A search in euros, Paris to Lima, and nothing queued yet.</summary>
    public static async Task<Guid> SeedSearchAsync(this ApiFactory api)
    {
        var request = new SearchRequest(
            [new AirportCode("CDG")], new AirportCode("LIM"),
            DateRange.Unique(new DateOnly(2026, 12, 1)), [19],
            Enum.GetValues<DayOfWeek>(), Enum.GetValues<DayOfWeek>(), BaggageOption.CabinOnly, EUR, Then);
        var search = new SearchEntity
        {
            Id = Guid.NewGuid(),
            Criteria = ContractJson.Serialize(SearchCriteriaDto.Of(request)),
            Status = SearchStatus.Running,
            Phase = SearchPhase.Search,
            CreatedAt = Then,
        };
        await api.InDbAsync(db => { db.Searches.Add(search); return db.SaveChangesAsync(Cancellation); });
        return search.Id;
    }

    /// <summary>A results page to read: Paris to Lima on <paramref name="day"/> December, back 19 days later.</summary>
    public static JobEntity SearchJob(Guid searchId, DateTimeOffset createdAt, int day = 1, JobStatus status = JobStatus.Queued) => new()
    {
        Id = Guid.NewGuid(),
        SearchId = searchId,
        Kind = JobKind.Search,
        Payload = ContractJson.Serialize(PriceQueryDto.Of(new PriceQuery(
            new Domain.Common.Route(new AirportCode("CDG"), new AirportCode("LIM")), TripType.RoundTrip,
            DateRange.Unique(new DateOnly(2026, 12, day)), DateRange.Unique(new DateOnly(2026, 12, day + 19)),
            BaggageOption.CabinOnly))),
        Status = status,
        CreatedAt = createdAt,
    };

    public static async Task SeedAsync(this ApiFactory api, params JobEntity[] jobs) =>
        await api.InDbAsync(db => { db.Jobs.AddRange(jobs); return db.SaveChangesAsync(Cancellation); });

    /// <summary>One search job queued for a new search in euros.</summary>
    public static async Task<JobEntity> SeedOneSearchJobAsync(this ApiFactory api)
    {
        JobEntity job = SearchJob(await api.SeedSearchAsync(), Then);
        await api.SeedAsync(job);
        return job;
    }

    /// <summary>
    /// A search job already read (5th of December, back the 24th), the 650 sighting it gave, and
    /// the verification of that sighting, queued. Two other pages of the same search, read
    /// before and after it (the 1st and the 9th): neither the search's first query nor its last
    /// is the sighting's.
    /// </summary>
    public static async Task<(JobEntity Verify, Guid SightingId)> SeedVerificationAsync(this ApiFactory api)
    {
        Guid searchId = await api.SeedSearchAsync();
        JobEntity before = SearchJob(searchId, Then.AddMinutes(-1), day: 1, status: JobStatus.Done);
        JobEntity read = SearchJob(searchId, Then, day: 5, status: JobStatus.Done);
        JobEntity after = SearchJob(searchId, Then.AddSeconds(30), day: 9, status: JobStatus.Done);
        var sighting = new SightingEntity
        {
            Id = Guid.NewGuid(),
            JobId = read.Id,
            SearchId = searchId,
            Body = ContractJson.Serialize(Sighting(650m)),
            ObservedAt = Then,
        };
        var verify = new JobEntity
        {
            Id = Guid.NewGuid(),
            SearchId = searchId,
            Kind = JobKind.Verify,
            Payload = sighting.Body,
            SightingId = sighting.Id,
            Status = JobStatus.Queued,
            CreatedAt = Then.AddMinutes(1),
        };
        await api.InDbAsync(db =>
        {
            db.Jobs.AddRange(before, read, after, verify);
            db.Sightings.Add(sighting);
            return db.SaveChangesAsync(Cancellation);
        });
        return (verify, sighting.Id);
    }

    // —————————————————————— WIRE ——————————————————————

    public static async Task<HttpResponseMessage> PostAsync<T>(this HttpClient client, Uri route, T message) =>
        await client.PostAsJsonAsync(route, message, ContractJson.Options, Cancellation);

    public static async Task<HttpResponseMessage> PostRawAsync(this HttpClient client, Uri route, string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        return await client.PostAsync(route, content, Cancellation);
    }

    public static async Task<ClaimedJobDto> ClaimAsync(this HttpClient worker)
    {
        HttpResponseMessage response = await worker.PostAsync(Claim, new ClaimRequest(WorkerContract.Version));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<ClaimedJobDto>(ContractJson.Options, Cancellation))!;
    }

    public static Task<HttpResponseMessage> ReportAsync(this HttpClient worker, ClaimedJobDto claimed, ResultRequest result) =>
        worker.PostAsync(ResultOf(claimed.JobId), result);

    public static ResultRequest Done(this ClaimedJobDto claimed, params SightingDto[] sightings) =>
        new(WorkerContract.Version, claimed.LeaseId, ResultStatus.Done, Sightings: sightings);

    public static ResultRequest Verified(this ClaimedJobDto claimed, params TicketDto[] tickets) =>
        new(WorkerContract.Version, claimed.LeaseId, ResultStatus.Done, Tickets: tickets);

    public static ResultRequest Failed(this ClaimedJobDto claimed) =>
        new(WorkerContract.Version, claimed.LeaseId, ResultStatus.Failed, Reason: "page did not load");
}
