using Api.Contracts;
using Api.Jobs;
using Api.Persistence;
using Api.Searches;
using Domain.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.IntegrationTests;

/// <summary>Against the real PostgreSQL, migrated by the Api at startup.</summary>
public sealed class PersistenceTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static async Task<T> InNewScopeAsync<T>(Func<InterlineaDbContext, Task<T>> work)
    {
        await using AsyncServiceScope scope = (await ApiFactory.GetAsync()).Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<InterlineaDbContext>());
    }

    /// <summary>Paris to Lima, leaving between the 1st and the 3rd of December for 19 nights.</summary>
    private static SearchRequest ParisToLima() => new(
        [new AirportCode("CDG")], new AirportCode("LIM"),
        new DateRange(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 3)), [19],
        Enum.GetValues<DayOfWeek>(), Enum.GetValues<DayOfWeek>(), BaggageOption.CabinOnly, EUR, Now);

    private static (AirportCode, DateOnly, DateOnly?)[] TripsOf(SearchRequest request) =>
        [.. request.Candidates.Select(trip => (trip.Origin, trip.Departure, trip.Return))];

    [Fact]
    public async Task Search_SavedAndReloaded_KeepsItsCriteriaAndState()
    {
        // Arrange — jsonb rewrites the document (key order, spacing): only its meaning must survive.
        SearchRequest request = ParisToLima();
        var search = new SearchEntity
        {
            Id = Guid.NewGuid(),
            Criteria = ContractJson.Serialize(SearchCriteriaDto.Of(request)),
            Status = SearchStatus.Paused,
            Phase = SearchPhase.Verify,
            CreatedAt = Now,
            PauseReason = "session_expired",
        };
        await InNewScopeAsync(async db => { db.Searches.Add(search); return await db.SaveChangesAsync(TestContext.Current.CancellationToken); });

        // Act
        SearchEntity reloaded = await InNewScopeAsync(db => db.Searches.SingleAsync(s => s.Id == search.Id, TestContext.Current.CancellationToken));

        // Assert
        reloaded.Status.Should().Be(SearchStatus.Paused);
        reloaded.Phase.Should().Be(SearchPhase.Verify);
        reloaded.PauseReason.Should().Be("session_expired");
        TripsOf(ContractJson.Deserialize<SearchCriteriaDto>(reloaded.Criteria).ToDomain(Now)).Should().Equal(TripsOf(request));
    }

    [Fact]
    public async Task Job_SavedAndReloaded_KeepsItsQueueState()
    {
        // Arrange
        var search = new SearchEntity { Id = Guid.NewGuid(), Criteria = "{}", CreatedAt = Now };
        var job = new JobEntity
        {
            Id = Guid.NewGuid(),
            SearchId = search.Id,
            Kind = JobKind.Verify,
            Payload = """{ "journeys": [], "price": { "amount": 1, "currency": "EUR" } }""",
            SightingId = Guid.NewGuid(),
            Status = JobStatus.Claimed,
            CreatedAt = Now,
            ClaimedUntil = Now.AddMinutes(5),
            Attempts = 2,
            FailureReason = "page did not load",
        };
        await InNewScopeAsync(async db =>
        {
            db.Searches.Add(search);
            db.Jobs.Add(job);
            return await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        });

        // Act
        JobEntity reloaded = await InNewScopeAsync(db => db.Jobs.SingleAsync(j => j.Id == job.Id, TestContext.Current.CancellationToken));

        // Assert
        reloaded.Should().BeEquivalentTo(job, options => options.Excluding(j => j.Payload));
    }
}
