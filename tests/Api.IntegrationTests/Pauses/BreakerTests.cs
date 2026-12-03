using System.Net;
using Api.CircuitBreaker;
using Api.Contracts;
using Api.IntegrationTests.Currencies;
using Api.Jobs;
using Api.Searches;
using Microsoft.EntityFrameworkCore;
using static Api.IntegrationTests.Orchestration.OrchestrationKit;
using static Api.IntegrationTests.Worker.WorkerKit;

namespace Api.IntegrationTests.Pauses;

/// <summary>
/// The circuit breaker and the Google session, through the real routes, on a clock the test
/// moves by hand. A claim waits 5 seconds on an empty queue: a halted claim answers at once with
/// a job still queued, so a 204 here can only come from the halt. And no test claims on an empty
/// queue: on a clock that does not move, its 5 seconds never pass.
/// </summary>
public sealed class BreakerTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan FourHours = TimeSpan.FromHours(4);

    /// <summary>One per test: xunit builds the class anew for each.</summary>
    private readonly ManualClock _clock = new(Start);

    private async Task<ApiFactory> NewHaltingApiAsync() =>
        (await ApiFactory.GetAsync()).WithOwnDatabase(new Dictionary<string, string>
        {
            ["Jobs:ClaimWait"] = "00:00:05",
            ["Jobs:MaxAttempts"] = "1",
            ["Jobs:MinClaimInterval"] = "00:00:00",
            ["SearchRules:VerifyTopN"] = "2",
            ["CircuitBreaker:Pause"] = "04:00:00",
        }, clock: _clock);

    private static ResultRequest Degraded(ClaimedJobDto claimed) => new(WorkerContract.Version, claimed.LeaseId, ResultStatus.Degraded);

    private static async Task<HttpStatusCode> ClaimStatusAsync(ApiFactory api)
    {
        using HttpClient worker = api.Worker();
        return (await worker.PostAsync(Claim, new ClaimRequest(WorkerContract.Version))).StatusCode;
    }

    private static async Task ReportSessionAsync(ApiFactory api, WorkerSessionState state)
    {
        using HttpClient worker = api.Worker();
        (await worker.PostAsync(Route("/worker/session"), new SessionRequest(WorkerContract.Version, state)))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // —————————————————————— THE BREAKER ——————————————————————

    [Fact]
    public async Task ADegradedPage_ClosesTheClaim_AndShowsTheSearchPausedFourHours()
    {
        // Arrange
        await using ApiFactory api = await NewHaltingApiAsync();
        Guid search = await api.StartAsync(ParisToLima());
        using HttpClient worker = api.Worker();
        ClaimedJobDto page = await worker.ClaimAsync();

        // Act
        await worker.ReportAsync(page, Degraded(page));

        // Assert — the page is back in the queue, and still not handed out.
        (await ClaimStatusAsync(api)).Should().Be(HttpStatusCode.NoContent);
        SearchStatusDto status = await api.StatusAsync(search);
        (status.Status, status.PauseReason, status.ResumesAt).Should().Be((SearchStatus.Paused, "degraded", Start + FourHours));
    }

    [Fact]
    public async Task TheBreaker_IsReadBackByARestartedApi()
    {
        // Arrange — opened, then the Api restarts: a pod restarted in the middle of a detection.
        await using ApiFactory api = await NewHaltingApiAsync();
        await api.StartAsync(ParisToLima());
        using HttpClient worker = api.Worker();
        ClaimedJobDto page = await worker.ClaimAsync();
        await worker.ReportAsync(page, Degraded(page));
        await using ApiFactory restarted = api.Restarted();

        // Act
        HttpStatusCode claim = await ClaimStatusAsync(restarted);

        // Assert
        claim.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task AtItsReopening_TheClaimTakesAgain_AndTheSearchRunsOn_WithWhatItHadRead()
    {
        // Arrange — the 1st of December read, the 2nd degraded.
        await using ApiFactory api = await NewHaltingApiAsync();
        Guid search = await api.StartAsync(ParisToLima(days: 2));
        using HttpClient worker = api.Worker();
        ClaimedJobDto read = await worker.ClaimAsync();
        ClaimedJobDto degraded = await worker.ClaimAsync();
        await worker.ReportAsync(read, read.Done(Sighting(700m, Trip(12, 12))));
        await worker.ReportAsync(degraded, Degraded(degraded));
        _clock.Advance(FourHours);

        // Act
        ClaimedJobDto again = await worker.ClaimAsync();

        // Assert
        again.JobId.Should().Be(degraded.JobId);
        SearchStatusDto status = await api.StatusAsync(search);
        (status.Status, status.PauseReason, status.ResumesAt).Should().Be((SearchStatus.Running, null, null));
        (await api.SightingsOfAsync(read.JobId)).Should().HaveCount(1);
    }

    [Fact]
    public async Task ASecondBeforeItsReopening_TheBreakerStillHolds()
    {
        // Arrange
        await using ApiFactory api = await NewHaltingApiAsync();
        await api.StartAsync(ParisToLima());
        using HttpClient worker = api.Worker();
        ClaimedJobDto page = await worker.ClaimAsync();
        await worker.ReportAsync(page, Degraded(page));
        _clock.Advance(FourHours - TimeSpan.FromSeconds(1));

        // Act
        HttpStatusCode claim = await ClaimStatusAsync(api);

        // Assert
        claim.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task ASecondDetection_DoesNotPushTheReopeningBack()
    {
        // Arrange — two pages out; the first comes back degraded, the second an hour later.
        await using ApiFactory api = await NewHaltingApiAsync();
        Guid search = await api.StartAsync(ParisToLima(days: 2));
        using HttpClient worker = api.Worker();
        ClaimedJobDto first = await worker.ClaimAsync();
        ClaimedJobDto second = await worker.ClaimAsync();
        await worker.ReportAsync(first, Degraded(first));
        _clock.Advance(TimeSpan.FromHours(1));

        // Act
        await worker.ReportAsync(second, Degraded(second));

        // Assert — one detection, one pause.
        (await api.StatusAsync(search)).ResumesAt.Should().Be(Start + FourHours);
    }

    [Fact]
    public async Task ACompletedSearch_IsNotShownPaused()
    {
        // Arrange — one search over (no flight), another one detected afterwards.
        await using ApiFactory api = await NewHaltingApiAsync();
        Guid over = await api.StartAsync(ParisToLima());
        using HttpClient worker = api.Worker();
        ClaimedJobDto empty = await worker.ClaimAsync();
        await worker.ReportAsync(empty, empty.Done());
        await api.StartAsync(ParisToLima());
        ClaimedJobDto page = await worker.ClaimAsync();
        await worker.ReportAsync(page, Degraded(page));

        // Act
        SearchStatusDto status = await api.StatusAsync(over);

        // Assert
        (status.Status, status.PauseReason, status.ResumesAt).Should().Be((SearchStatus.Completed, null, null));
    }

    // —————————————————————— THE SESSION ——————————————————————

    [Fact]
    public async Task AnExpiredSession_ClosesTheClaim_AndPausesWithoutAResumeTime()
    {
        // Arrange
        await using ApiFactory api = await NewHaltingApiAsync();
        Guid search = await api.StartAsync(ParisToLima());

        // Act
        await ReportSessionAsync(api, WorkerSessionState.Expired);

        // Assert
        (await ClaimStatusAsync(api)).Should().Be(HttpStatusCode.NoContent);
        SearchStatusDto status = await api.StatusAsync(search);
        (status.Status, status.PauseReason, status.ResumesAt).Should().Be((SearchStatus.Paused, "session_expired", null));
    }

    [Fact]
    public async Task ASessionAliveAgain_ReopensTheClaim()
    {
        // Arrange — a new profile was provided.
        await using ApiFactory api = await NewHaltingApiAsync();
        Guid search = await api.StartAsync(ParisToLima());
        await ReportSessionAsync(api, WorkerSessionState.Expired);

        // Act
        await ReportSessionAsync(api, WorkerSessionState.Alive);

        // Assert
        (await ClaimStatusAsync(api)).Should().Be(HttpStatusCode.OK);
        (await api.StatusAsync(search)).Status.Should().Be(SearchStatus.Running);
    }

    [Fact]
    public async Task AnExpiredSession_DuringABreak_WaitsForAHand_NotForTheClock()
    {
        // Arrange — detected, then the session dies: the breaker's hour does not end it.
        await using ApiFactory api = await NewHaltingApiAsync();
        Guid search = await api.StartAsync(ParisToLima());
        using HttpClient worker = api.Worker();
        ClaimedJobDto page = await worker.ClaimAsync();
        await worker.ReportAsync(page, Degraded(page));

        // Act
        await ReportSessionAsync(api, WorkerSessionState.Expired);

        // Assert
        SearchStatusDto status = await api.StatusAsync(search);
        (status.Status, status.PauseReason, status.ResumesAt).Should().Be((SearchStatus.Paused, "session_expired", null));
    }

    // —————————————————————— THE ESTIMATE ——————————————————————

    [Fact]
    public async Task TheEstimate_CountsTheSearchesAhead_AtTheMeasuredCost()
    {
        // Arrange — A asked before B. A's page takes 6 seconds and shows one flight: one panel
        // left for A. B: its page and up to 2 panels, behind A's panel.
        await using ApiFactory api = await NewHaltingApiAsync();
        Guid a = await api.StartAsync(ParisToLima());
        _clock.Advance(TimeSpan.FromSeconds(1));
        Guid b = await api.StartAsync(ParisToLima());
        using HttpClient worker = api.Worker();
        ClaimedJobDto page = await worker.ClaimAsync();
        _clock.Advance(TimeSpan.FromSeconds(6));
        await worker.ReportAsync(page, page.Done(Sighting(700m, Trip(12, 12))));

        // Act
        SearchStatusDto first = await api.StatusAsync(a);
        SearchStatusDto second = await api.StatusAsync(b);

        // Assert — A: 1 panel; B: 1 panel ahead + 1 page + 2 panels; 6 s each.
        first.EstimatedCompletionAt.Should().Be(_clock.Now.AddSeconds(6));
        second.EstimatedCompletionAt.Should().Be(_clock.Now.AddSeconds(24));
    }

    [Fact]
    public async Task DuringABreak_TheEstimateStartsAtTheReopening()
    {
        // Arrange — one page read in 6 seconds, the other degraded.
        await using ApiFactory api = await NewHaltingApiAsync();
        Guid search = await api.StartAsync(ParisToLima(days: 2));
        using HttpClient worker = api.Worker();
        ClaimedJobDto read = await worker.ClaimAsync();
        ClaimedJobDto degraded = await worker.ClaimAsync();
        _clock.Advance(TimeSpan.FromSeconds(6));
        await worker.ReportAsync(read, read.Done(Sighting(700m, Trip(12, 12))));
        await worker.ReportAsync(degraded, Degraded(degraded));

        // Act
        SearchStatusDto status = await api.StatusAsync(search);

        // Assert — after the reopening: the page again and up to 2 panels, 6 s each.
        status.EstimatedCompletionAt.Should().Be(_clock.Now + FourHours + TimeSpan.FromSeconds(18));
    }

    [Fact]
    public async Task AFinishedSearch_HasNoEstimate()
    {
        // Arrange
        await using ApiFactory api = await NewHaltingApiAsync();
        Guid search = await api.StartAsync(ParisToLima());
        using HttpClient worker = api.Worker();
        ClaimedJobDto empty = await worker.ClaimAsync();
        await worker.ReportAsync(empty, empty.Done());

        // Act
        SearchStatusDto status = await api.StatusAsync(search);

        // Assert
        (status.Status, status.EstimatedCompletionAt).Should().Be((SearchStatus.Completed, null));
    }
}
