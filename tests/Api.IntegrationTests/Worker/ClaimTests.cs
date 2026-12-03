using System.Net;
using Api.Jobs;
using Api.IntegrationTests.Currencies;
using static Api.IntegrationTests.Orchestration.OrchestrationKit;
using static Api.IntegrationTests.Worker.WorkerKit;

namespace Api.IntegrationTests.Worker;

/// <summary>Taking a job, and holding it while the work goes on.</summary>
public sealed class ClaimTests
{
    [Fact]
    public async Task Claim_TakesTheOldestQueuedJob_AndLeasesIt()
    {
        // Arrange — queued out of order, behind an older job already done and an older one abandoned.
        await using ApiFactory api = await NewApiAsync();
        Guid search = await api.SeedSearchAsync();
        JobEntity oldest = SearchJob(search, Then.AddMinutes(1), day: 2);
        await api.SeedAsync(
            SearchJob(search, Then, status: JobStatus.Done),
            SearchJob(search, Then.AddSeconds(30), status: JobStatus.Abandoned),
            SearchJob(search, Then.AddMinutes(3), day: 3),
            oldest,
            SearchJob(search, Then.AddMinutes(2), day: 4));
        using HttpClient worker = api.Worker();
        DateTimeOffset before = api.Now();

        // Act
        ClaimedJobDto claimed = await worker.ClaimAsync();

        // Assert — the query the worker receives is the one queued, in the search's currency.
        DateTimeOffset after = api.Now();
        claimed.JobId.Should().Be(oldest.Id);
        claimed.Contract.Should().Be(1);
        claimed.Kind.Should().Be(JobKind.Search);
        claimed.Currency.Should().Be("EUR");
        claimed.Query!.DepartureFrom.Should().Be(new DateOnly(2026, 12, 2));
        claimed.Sighting.Should().BeNull();
        JobEntity leased = await api.JobAsync(oldest.Id);
        leased.Status.Should().Be(JobStatus.Claimed);
        leased.LeaseId.Should().Be(claimed.LeaseId);
        leased.ClaimedUntil.Should().BeOnOrAfter(before + Lease).And.BeOnOrBefore(after + Lease);
    }

    [Fact]
    public async Task Claim_OfAVerification_HandsTheSightingToCheck()
    {
        // Arrange
        await using ApiFactory api = await NewApiAsync();
        (JobEntity verify, _) = await api.SeedVerificationAsync();
        using HttpClient worker = api.Worker();

        // Act
        ClaimedJobDto claimed = await worker.ClaimAsync();

        // Assert
        claimed.JobId.Should().Be(verify.Id);
        claimed.Kind.Should().Be(JobKind.Verify);
        claimed.Sighting!.Price.Should().Be(new Api.Contracts.MoneyDto(650m, "EUR"));
    }

    [Fact]
    public async Task Claim_OfAVerification_HandsTheQueryOfThePageItsPriceWasReadOn()
    {
        // Arrange — the sighting was read on the 5th of December's page; the search read the 1st's
        // before it and the 9th's after. The worker needs the way back's date to open the
        // returns, and the panel.
        await using ApiFactory api = await NewApiAsync();
        await api.SeedVerificationAsync();
        using HttpClient worker = api.Worker();

        // Act
        ClaimedJobDto claimed = await worker.ClaimAsync();

        // Assert
        (claimed.Query!.From, claimed.Query.To).Should().Be(("CDG", "LIM"));
        (claimed.Query.DepartureFrom, claimed.Query.ReturnFrom).Should().Be((new DateOnly(2026, 12, 5), new DateOnly(2026, 12, 24)));
    }

    [Fact]
    public async Task Claim_ConcurrentClaims_NeverTakeTheSameJob()
    {
        // Arrange — five jobs, five workers asking at once.
        await using ApiFactory api = await NewApiAsync();
        Guid search = await api.SeedSearchAsync();
        JobEntity[] jobs = [.. Enumerable.Range(1, 5).Select(day => SearchJob(search, Then, day))];
        await api.SeedAsync(jobs);
        HttpClient[] workers = [.. jobs.Select(_ => api.Worker())];

        // Act
        ClaimedJobDto[] claimed = await Task.WhenAll(workers.Select(worker => worker.ClaimAsync()));

        // Assert
        claimed.Select(c => c.JobId).Should().BeEquivalentTo(jobs.Select(j => j.Id));
        foreach (HttpClient worker in workers)
            worker.Dispose();
    }

    [Fact]
    public async Task Claim_WithEveryJobLeased_AnswersNoContent()
    {
        // Arrange
        await using ApiFactory api = await NewApiAsync();
        await api.SeedOneSearchJobAsync();
        using HttpClient worker = api.Worker();
        await worker.ClaimAsync();

        // Act
        HttpResponseMessage response = await worker.PostAsync(Claim, new ClaimRequest(WorkerContract.Version));

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Claim_OfAJobWhoseLeaseExpired_TakesItAgainUnderANewLease()
    {
        // Arrange — the worker died holding the job: nothing is lost, the job comes back.
        await using ApiFactory api = await NewApiAsync();
        JobEntity job = await api.SeedOneSearchJobAsync();
        using HttpClient worker = api.Worker();
        ClaimedJobDto first = await worker.ClaimAsync();
        await api.LeaseUntilAsync(job.Id, api.Now().AddSeconds(-1));

        // Act
        ClaimedJobDto second = await worker.ClaimAsync();

        // Assert
        second.JobId.Should().Be(job.Id);
        second.LeaseId.Should().NotBe(first.LeaseId);
    }

    [Fact]
    public async Task Progress_ExtendsTheLease()
    {
        // Arrange — a lease about to run out.
        await using ApiFactory api = await NewApiAsync();
        JobEntity job = await api.SeedOneSearchJobAsync();
        using HttpClient worker = api.Worker();
        ClaimedJobDto claimed = await worker.ClaimAsync();
        await api.LeaseUntilAsync(job.Id, api.Now().AddSeconds(5));
        DateTimeOffset before = api.Now();

        // Act
        HttpResponseMessage response = await worker.PostAsync(ProgressOf(job.Id),
            new ProgressRequest(WorkerContract.Version, claimed.LeaseId, LoadsDone: 1, AverageLoadSeconds: 12.5));

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await api.JobAsync(job.Id)).ClaimedUntil.Should().BeOnOrAfter(before + Lease);
    }

    [Fact]
    public async Task Progress_UnderALeaseThatWasTakenBack_IsAConflict()
    {
        // Arrange — the lease expired and the job was claimed again.
        await using ApiFactory api = await NewApiAsync();
        JobEntity job = await api.SeedOneSearchJobAsync();
        using HttpClient worker = api.Worker();
        ClaimedJobDto stale = await worker.ClaimAsync();
        await api.LeaseUntilAsync(job.Id, api.Now().AddSeconds(-1));
        ClaimedJobDto current = await worker.ClaimAsync();

        // Act
        HttpResponseMessage response = await worker.PostAsync(ProgressOf(job.Id),
            new ProgressRequest(WorkerContract.Version, stale.LeaseId, LoadsDone: 1, AverageLoadSeconds: 12.5));

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await api.JobAsync(job.Id)).LeaseId.Should().Be(current.LeaseId);
    }

    // —————————————————————— AFTER A FAILURE ——————————————————————

    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);

    /// <summary>A minute before a failed job is taken again; a claim answers at once, the clock being frozen.</summary>
    private static async Task<ApiFactory> NewRetryApiAsync(ManualClock clock) =>
        (await ApiFactory.GetAsync()).WithOwnDatabase(new Dictionary<string, string>
        {
            ["Jobs:LeaseDuration"] = "00:02:00",
            ["Jobs:ClaimWait"] = "00:00:00",
            ["Jobs:MaxAttempts"] = "3",
            ["Jobs:RetryDelay"] = "00:01:00",
            ["Jobs:MinClaimInterval"] = "00:00:00",
        }, clock: clock);

    // —————————————————————— THE PACE OF THE CLAIMS ——————————————————————

    private static readonly TimeSpan MinClaimInterval = TimeSpan.FromSeconds(20);

    /// <summary>Twenty seconds between two claims, whatever the jobs; a claim answers at once, the clock being frozen.</summary>
    private static async Task<ApiFactory> NewPacedApiAsync(ManualClock clock) =>
        (await ApiFactory.GetAsync()).WithOwnDatabase(new Dictionary<string, string>
        {
            ["Jobs:LeaseDuration"] = "00:02:00",
            ["Jobs:ClaimWait"] = "00:00:00",
            ["Jobs:MaxAttempts"] = "3",
            ["Jobs:RetryDelay"] = "00:00:00",
            ["Jobs:MinClaimInterval"] = "00:00:20",
        }, clock: clock);

    [Fact]
    public async Task Claim_RightAfterAnother_WaitsTheMinClaimInterval_EvenForAnotherJob()
    {
        // Arrange — measured on 2026-12-03: six jobs of one search claimed and loaded from Google
        // within two seconds, each failing at once. The retry delay holds one job back, not the others.
        var clock = new ManualClock(Then.AddHours(1));
        await using ApiFactory api = await NewPacedApiAsync(clock);
        Guid search = await api.SeedSearchAsync();
        JobEntity first = SearchJob(search, Then, day: 1);
        JobEntity second = SearchJob(search, Then.AddMinutes(1), day: 2);
        await api.SeedAsync(first, second);
        using HttpClient worker = api.Worker();
        ClaimedJobDto taken = await worker.ClaimAsync();
        await worker.ReportAsync(taken, taken.Done());

        // Act
        ClaimedJobDto? atOnce = await worker.ClaimOrNothingAsync();
        clock.Advance(MinClaimInterval - TimeSpan.FromSeconds(1));
        ClaimedJobDto? tooSoon = await worker.ClaimOrNothingAsync();
        clock.Advance(TimeSpan.FromSeconds(1));
        ClaimedJobDto? onTime = await worker.ClaimOrNothingAsync();

        // Assert
        (atOnce, tooSoon).Should().Be(((ClaimedJobDto?)null, (ClaimedJobDto?)null));
        (taken.JobId, onTime!.JobId).Should().Be((first.Id, second.Id));
    }

    [Fact]
    public async Task Claim_CountsTheIntervalFromTheLastClaim_NotTheFirst()
    {
        // Arrange — three jobs: the first claimed, the second 20 seconds later; the third must wait
        // 20 seconds from the second, though the first is 20 seconds behind already.
        var clock = new ManualClock(Then.AddHours(1));
        await using ApiFactory api = await NewPacedApiAsync(clock);
        Guid search = await api.SeedSearchAsync();
        await api.SeedAsync(SearchJob(search, Then, day: 1), SearchJob(search, Then.AddMinutes(1), day: 2),
            SearchJob(search, Then.AddMinutes(2), day: 3));
        using HttpClient worker = api.Worker();
        ClaimedJobDto first = await worker.ClaimAsync();
        await worker.ReportAsync(first, first.Done());
        clock.Advance(MinClaimInterval);
        ClaimedJobDto second = await worker.ClaimAsync();
        await worker.ReportAsync(second, second.Done());

        // Act
        ClaimedJobDto? third = await worker.ClaimOrNothingAsync();

        // Assert
        third.Should().BeNull();
    }

    [Fact]
    public async Task Claim_OfTheFirstJobEver_IsNotHeldBack()
    {
        // Arrange
        var clock = new ManualClock(Then.AddHours(1));
        await using ApiFactory api = await NewPacedApiAsync(clock);
        JobEntity job = await api.SeedOneSearchJobAsync();
        using HttpClient worker = api.Worker();

        // Act
        ClaimedJobDto? claimed = await worker.ClaimOrNothingAsync();

        // Assert
        claimed!.JobId.Should().Be(job.Id);
    }

    [Theory]
    [InlineData("-00:00:01", false)]
    [InlineData("00:00:00", true)]
    public void MinClaimInterval_MayBeNothing_NeverNegative(string interval, bool valid)
    {
        // Act
        var options = new JobOptions
        {
            LeaseDuration = TimeSpan.FromMinutes(2),
            ClaimWait = TimeSpan.Zero,
            MaxAttempts = 3,
            RetryDelay = TimeSpan.Zero,
            MinClaimInterval = TimeSpan.Parse(interval, System.Globalization.CultureInfo.InvariantCulture),
        };

        // Assert
        options.IsValid.Should().Be(valid);
    }

    [Fact]
    public async Task Claim_OfAJobThatJustFailed_WaitsTheRetryDelay()
    {
        // Arrange — read again at once, the same page would be the second load within a second:
        // measured on 2026-12-03, that one got Google's captcha, twice.
        var clock = new ManualClock(Then.AddHours(1));
        await using ApiFactory api = await NewRetryApiAsync(clock);
        JobEntity job = await api.SeedOneSearchJobAsync();
        using HttpClient worker = api.Worker();
        ClaimedJobDto first = await worker.ClaimAsync();
        await worker.ReportAsync(first, first.Failed());

        // Act
        clock.Advance(RetryDelay - TimeSpan.FromSeconds(1));
        ClaimedJobDto? tooSoon = await worker.ClaimOrNothingAsync();
        clock.Advance(TimeSpan.FromSeconds(1));
        ClaimedJobDto? onTime = await worker.ClaimOrNothingAsync();

        // Assert
        tooSoon.Should().BeNull();
        onTime!.JobId.Should().Be(job.Id);
    }

    [Fact]
    public async Task Claim_OfAJobThatFailedAfterALongRead_CountsTheDelayFromTheFailure()
    {
        // Arrange — 40 seconds of reading, then the failure: the next load must come a minute
        // after the last one, not a minute after the claim.
        var clock = new ManualClock(Then.AddHours(1));
        await using ApiFactory api = await NewRetryApiAsync(clock);
        await api.SeedOneSearchJobAsync();
        using HttpClient worker = api.Worker();
        ClaimedJobDto first = await worker.ClaimAsync();
        clock.Advance(TimeSpan.FromSeconds(40));
        await worker.ReportAsync(first, first.Failed());

        // Act
        clock.Advance(RetryDelay - TimeSpan.FromSeconds(1));
        ClaimedJobDto? tooSoon = await worker.ClaimOrNothingAsync();

        // Assert
        tooSoon.Should().BeNull();
    }

    [Theory]
    [InlineData("-00:00:01", false)]
    [InlineData("00:00:00", true)]
    public void RetryDelay_MayBeNothing_NeverNegative(string delay, bool valid)
    {
        // Act
        var options = new JobOptions
        {
            LeaseDuration = TimeSpan.FromMinutes(2),
            ClaimWait = TimeSpan.Zero,
            MaxAttempts = 3,
            RetryDelay = TimeSpan.Parse(delay, System.Globalization.CultureInfo.InvariantCulture),
        };

        // Assert
        options.IsValid.Should().Be(valid);
    }

    [Fact]
    public async Task Claim_WhileAFailedJobWaits_TakesTheNextJob()
    {
        // Arrange — the failed job is the oldest: it would come first without the delay.
        var clock = new ManualClock(Then.AddHours(1));
        await using ApiFactory api = await NewRetryApiAsync(clock);
        Guid search = await api.SeedSearchAsync();
        JobEntity oldest = SearchJob(search, Then, day: 1);
        JobEntity younger = SearchJob(search, Then.AddMinutes(1), day: 2);
        await api.SeedAsync(oldest, younger);
        using HttpClient worker = api.Worker();
        ClaimedJobDto first = await worker.ClaimAsync();
        await worker.ReportAsync(first, first.Failed());

        // Act
        ClaimedJobDto next = await worker.ClaimAsync();

        // Assert
        (first.JobId, next.JobId).Should().Be((oldest.Id, younger.Id));
    }

    [Fact]
    public async Task Claim_OfAJobWhoseLeaseRanOut_DoesNotWaitTheRetryDelay()
    {
        // Arrange — no failure here: the worker died. Nothing was loaded twice in a row.
        var clock = new ManualClock(Then.AddHours(1));
        await using ApiFactory api = await NewRetryApiAsync(clock);
        JobEntity job = await api.SeedOneSearchJobAsync();
        using HttpClient worker = api.Worker();
        await worker.ClaimAsync();
        clock.Advance(Lease + TimeSpan.FromSeconds(1));

        // Act
        ClaimedJobDto? again = await worker.ClaimOrNothingAsync();

        // Assert
        again!.JobId.Should().Be(job.Id);
    }
}
