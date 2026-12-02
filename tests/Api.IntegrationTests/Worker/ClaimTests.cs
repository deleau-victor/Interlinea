using System.Net;
using Api.Jobs;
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
}
