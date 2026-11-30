using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Api.Contracts;
using Api.Jobs;
using Api.Persistence;
using Api.Searches;
using Domain.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.IntegrationTests;

public sealed class SearchEndpointsTests
{
    private static readonly Uri Searches = new("/searches", UriKind.Relative);

    /// <summary>Paris to Lima, leaving between the 1st and the 3rd of December 2027 for 19 nights: three trips.</summary>
    private static SearchCriteriaDto ParisToLima(string destination = "LIM") => new(
        ["CDG"], destination, new DateOnly(2027, 12, 1), new DateOnly(2027, 12, 3), [19],
        Enum.GetValues<DayOfWeek>(), Enum.GetValues<DayOfWeek>(), BaggageOption.CabinOnly, "EUR");

    private static async Task<HttpClient> ClientAsync(string? token) => (await ApiFactory.GetAsync()).CreateClient(token);

    private static async Task<Guid> StartAsync(SearchCriteriaDto criteria)
    {
        using HttpClient client = await ClientAsync(ApiFactory.UserToken);
        HttpResponseMessage response = await client.PostAsJsonAsync(Searches, criteria, ContractJson.Options, TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        return (await response.Content.ReadFromJsonAsync<SearchStartedDto>(ContractJson.Options, TestContext.Current.CancellationToken))!.Id;
    }

    private static async Task<List<JobEntity>> JobsOfAsync(Guid searchId)
    {
        await using AsyncServiceScope scope = (await ApiFactory.GetAsync()).Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<InterlineaDbContext>()
            .Jobs.Where(job => job.SearchId == searchId).ToListAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Start_WithoutToken_IsUnauthorized()
    {
        // Arrange
        using HttpClient client = await ClientAsync(token: null);

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(Searches, ParisToLima(), ContractJson.Options, TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Start_WithAnUnknownToken_IsUnauthorized()
    {
        // Arrange
        using HttpClient client = await ClientAsync("not-a-token");

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(Searches, ParisToLima(), ContractJson.Options, TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Start_WithTheWorkerToken_IsForbidden()
    {
        // Arrange — the worker reads Google; it does not start searches.
        using HttpClient client = await ClientAsync(ApiFactory.WorkerToken);

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(Searches, ParisToLima(), ContractJson.Options, TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Start_QueuesOneSearchJobPerRequestedTrip()
    {
        // Arrange & Act
        Guid id = await StartAsync(ParisToLima());

        // Assert — three trips, on their exact dates; not one query over the two date envelopes.
        List<JobEntity> jobs = await JobsOfAsync(id);
        jobs.Should().OnlyContain(job => job.Kind == JobKind.Search && job.Status == JobStatus.Queued);
        jobs.Select(job => ContractJson.Deserialize<PriceQueryDto>(job.Payload))
            .Select(query => (query.From, query.To, query.DepartureFrom.Day, query.DepartureTo.Day, query.ReturnFrom!.Value.Day, query.ReturnTo!.Value.Day))
            .Should().BeEquivalentTo(new[]
            {
                ("CDG", "LIM", 1, 1, 20, 20),
                ("CDG", "LIM", 2, 2, 21, 21),
                ("CDG", "LIM", 3, 3, 22, 22),
            });
    }

    [Fact]
    public async Task Start_WithCriteriaTheDomainRefuses_IsABadRequestCarryingTheDomainReason()
    {
        // Arrange — Paris to Paris: the domain refuses a destination among the origins.
        using HttpClient client = await ClientAsync(ApiFactory.UserToken);

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(Searches, ParisToLima(destination: "CDG"), ContractJson.Options, TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .Should().Contain("The destination cannot be one of the departure airports.");
    }

    [Fact]
    public async Task Status_OfAnUnknownSearch_IsNotFound()
    {
        // Arrange
        using HttpClient client = await ClientAsync(ApiFactory.UserToken);

        // Act
        HttpResponseMessage response = await client.GetAsync(new Uri($"/searches/{Guid.NewGuid()}", UriKind.Relative), TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Status_RightAfterTheStart_IsQueuedWithThreeLoadsPlanned()
    {
        // Arrange
        Guid id = await StartAsync(ParisToLima());
        using HttpClient client = await ClientAsync(ApiFactory.UserToken);

        // Act
        string body = await client.GetStringAsync(new Uri($"/searches/{id}", UriKind.Relative), TestContext.Current.CancellationToken);

        // Assert — read as raw JSON: this is what the Swagger shows.
        using var status = JsonDocument.Parse(body);
        status.RootElement.GetProperty("status").GetString().Should().Be("Queued");
        status.RootElement.GetProperty("phase").GetString().Should().Be("Search");
        status.RootElement.GetProperty("progress").GetProperty("done").GetInt32().Should().Be(0);
        status.RootElement.GetProperty("progress").GetProperty("planned").GetInt32().Should().Be(3);
    }

    [Fact]
    public async Task Status_WithTheWorkerToken_IsForbidden()
    {
        // Arrange
        Guid id = await StartAsync(ParisToLima());
        using HttpClient client = await ClientAsync(ApiFactory.WorkerToken);

        // Act
        HttpResponseMessage response = await client.GetAsync(new Uri($"/searches/{id}", UriKind.Relative), TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
