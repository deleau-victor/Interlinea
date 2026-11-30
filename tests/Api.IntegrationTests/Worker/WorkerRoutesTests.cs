using System.Globalization;
using System.Net;
using Api.CircuitBreaker;
using Api.Jobs;
using Microsoft.EntityFrameworkCore;
using static Api.IntegrationTests.Worker.WorkerKit;

namespace Api.IntegrationTests.Worker;

/// <summary>What holds on every worker route: the token, the contract version; and the session report.</summary>
public sealed class WorkerRoutesTests
{
    /// <summary>
    /// The four routes, each with a body. <c>{job}</c> and <c>{lease}</c> are those of a job
    /// claimed beforehand and <c>{contract}</c> the version under test, so that only what the
    /// test changes is wrong.
    /// </summary>
    public static TheoryData<string, string> Routes() => new()
    {
        { "/worker/jobs/claim", """{ "contract": {contract} }""" },
        { "/worker/jobs/{job}/progress", """{ "contract": {contract}, "leaseId": "{lease}", "loadsDone": 1, "averageLoadSeconds": 12.5 }""" },
        { "/worker/jobs/{job}/result", """{ "contract": {contract}, "leaseId": "{lease}", "status": "Done", "sightings": [] }""" },
        { "/worker/session", """{ "contract": {contract}, "state": "Alive" }""" },
    };

    /// <summary>One job claimed and another still queued: every route would succeed, but for what the test changes.</summary>
    private static async Task<(ApiFactory Api, ClaimedJobDto Claimed)> QueueWithAClaimedJobAsync()
    {
        ApiFactory api = await NewApiAsync();
        Guid search = await api.SeedSearchAsync();
        await api.SeedAsync(SearchJob(search, Then), SearchJob(search, Then.AddMinutes(1), day: 2));
        using HttpClient worker = api.Worker();
        return (api, await worker.ClaimAsync());
    }

    private static (Uri Route, string Json) Fill(string route, string body, ClaimedJobDto claimed, int contract) =>
        (Route(route.Replace("{job}", claimed.JobId.ToString(), StringComparison.Ordinal)),
         body.Replace("{lease}", claimed.LeaseId.ToString(), StringComparison.Ordinal)
             .Replace("{contract}", contract.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task AnyWorkerRoute_InTheCurrentContract_IsServed(string route, string body)
    {
        // Arrange — the control of the two tests below: the same calls, as they should be.
        (ApiFactory api, ClaimedJobDto claimed) = await QueueWithAClaimedJobAsync();
        await using ApiFactory _ = api;
        using HttpClient worker = api.Worker();
        (Uri uri, string json) = Fill(route, body, claimed, WorkerContract.Version);

        // Act
        HttpResponseMessage response = await worker.PostRawAsync(uri, json);

        // Assert
        response.IsSuccessStatusCode.Should().BeTrue($"{route} answered {response.StatusCode}");
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task AnyWorkerRoute_InAnotherContractVersion_IsRefused(string route, string body)
    {
        // Arrange — a worker left on an older or newer image.
        (ApiFactory api, ClaimedJobDto claimed) = await QueueWithAClaimedJobAsync();
        await using ApiFactory _ = api;
        using HttpClient worker = api.Worker();
        (Uri uri, string json) = Fill(route, body, claimed, contract: 2);

        // Act
        HttpResponseMessage response = await worker.PostRawAsync(uri, json);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task AnyWorkerRoute_WithTheUserToken_IsForbidden(string route, string body)
    {
        // Arrange
        (ApiFactory api, ClaimedJobDto claimed) = await QueueWithAClaimedJobAsync();
        await using ApiFactory _ = api;
        using HttpClient user = api.CreateClient(ApiFactory.UserToken);
        (Uri uri, string json) = Fill(route, body, claimed, WorkerContract.Version);

        // Act
        HttpResponseMessage response = await user.PostRawAsync(uri, json);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Session_Reported_IsKeptAsTheLastKnownState()
    {
        // Arrange — expired, then alive again once a new profile was provided.
        await using ApiFactory api = await NewApiAsync();
        using HttpClient worker = api.Worker();
        Uri session = Route("/worker/session");
        (await worker.PostAsync(session, new SessionRequest(WorkerContract.Version, WorkerSessionState.Expired)))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await api.InDbAsync(db => db.WorkerSession.SingleAsync(Cancellation))).State.Should().Be(WorkerSessionState.Expired);

        // Act
        HttpResponseMessage response = await worker.PostAsync(session, new SessionRequest(WorkerContract.Version, WorkerSessionState.Alive));

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await api.InDbAsync(db => db.WorkerSession.SingleAsync(Cancellation))).State.Should().Be(WorkerSessionState.Alive);
    }
}
