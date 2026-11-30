using System.Net;
using Api.Contracts;
using Api.Jobs;
using static Api.IntegrationTests.Worker.WorkerKit;

namespace Api.IntegrationTests.Worker;

/// <summary>
/// What a result does to its job. Three statuses that never mean the same thing — read (maybe
/// nothing), could not measure, degraded — and an answer applied once, whatever the network does.
/// </summary>
public sealed class ResultTests
{
    // —————————————————————— DONE ——————————————————————

    [Fact]
    public async Task Result_DoneWithSightings_RecordsThemAndClosesTheJob()
    {
        // Arrange
        await using ApiFactory api = await NewApiAsync();
        JobEntity job = await api.SeedOneSearchJobAsync();
        using HttpClient worker = api.Worker();
        ClaimedJobDto claimed = await worker.ClaimAsync();

        // Act
        HttpResponseMessage response = await worker.ReportAsync(claimed, claimed.Done(Sighting(600m), Sighting(700m)));

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await api.JobAsync(job.Id)).Status.Should().Be(JobStatus.Done);
        List<SightingEntity> recorded = await api.SightingsOfAsync(job.Id);
        recorded.Should().AllSatisfy(s => s.SearchId.Should().Be(job.SearchId));
        recorded.Select(s => ContractJson.Deserialize<SightingDto>(s.Body).Price.Amount).Should().BeEquivalentTo([600m, 700m]);
    }

    [Fact]
    public async Task Result_DoneWithAnEmptyList_MeansNoFlight_NotAFailure()
    {
        // Arrange
        await using ApiFactory api = await NewApiAsync();
        JobEntity job = await api.SeedOneSearchJobAsync();
        using HttpClient worker = api.Worker();
        ClaimedJobDto claimed = await worker.ClaimAsync();

        // Act
        HttpResponseMessage response = await worker.ReportAsync(claimed, claimed.Done());

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        JobEntity after = await api.JobAsync(job.Id);
        after.Status.Should().Be(JobStatus.Done);
        after.Attempts.Should().Be(0);
        (await api.SightingsOfAsync(job.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task Result_DoneWithoutAList_IsRefused()
    {
        // Arrange — a missing list must not read as "no flight".
        await using ApiFactory api = await NewApiAsync();
        JobEntity job = await api.SeedOneSearchJobAsync();
        using HttpClient worker = api.Worker();
        ClaimedJobDto claimed = await worker.ClaimAsync();

        // Act
        HttpResponseMessage response = await worker.ReportAsync(claimed, new ResultRequest(WorkerContract.Version, claimed.LeaseId, ResultStatus.Done));

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await api.JobAsync(job.Id)).Status.Should().Be(JobStatus.Claimed);
    }

    [Fact]
    public async Task Result_ASightingTheDomainRefuses_IsRefused()
    {
        // Arrange — a round trip whose return leaves Lima before the outbound lands there.
        await using ApiFactory api = await NewApiAsync();
        JobEntity job = await api.SeedOneSearchJobAsync();
        using HttpClient worker = api.Worker();
        ClaimedJobDto claimed = await worker.ClaimAsync();
        SightingDto valid = Sighting(600m);
        SightingDto backwards = valid with { Journeys = [valid.Journeys[1], valid.Journeys[0]] };

        // Act
        HttpResponseMessage response = await worker.ReportAsync(claimed, claimed.Done(backwards));

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await api.JobAsync(job.Id)).Status.Should().Be(JobStatus.Claimed);
    }

    [Fact]
    public async Task Result_ASightingInAnotherCurrency_IsRefused()
    {
        // Arrange — dollars for a search in euros.
        await using ApiFactory api = await NewApiAsync();
        JobEntity job = await api.SeedOneSearchJobAsync();
        using HttpClient worker = api.Worker();
        ClaimedJobDto claimed = await worker.ClaimAsync();

        // Act
        HttpResponseMessage response = await worker.ReportAsync(claimed, claimed.Done(Sighting(600m), Sighting(650m, USD)));

        // Assert — nothing of it is kept, not even the sighting in euros.
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await api.SightingsOfAsync(job.Id)).Should().BeEmpty();
        (await api.JobAsync(job.Id)).Status.Should().Be(JobStatus.Claimed);
    }

    [Fact]
    public async Task Result_DoneWithTickets_RecordsThemAgainstTheSightingTheyVerify()
    {
        // Arrange
        await using ApiFactory api = await NewApiAsync();
        (JobEntity verify, Guid sightingId) = await api.SeedVerificationAsync();
        using HttpClient worker = api.Worker();
        ClaimedJobDto claimed = await worker.ClaimAsync();

        // Act
        HttpResponseMessage response = await worker.ReportAsync(claimed, claimed.Verified(TicketAt(812m), TicketAt(790m)));

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await api.JobAsync(verify.Id)).Status.Should().Be(JobStatus.Done);
        List<TicketEntity> recorded = await api.TicketsOfAsync(verify.Id);
        recorded.Should().AllSatisfy(t => t.SightingId.Should().Be(sightingId));
        recorded.Select(t => ContractJson.Deserialize<TicketDto>(t.Body).Price.Amount).Should().BeEquivalentTo([812m, 790m]);
    }

    [Fact]
    public async Task Result_ATicketInAnotherCurrency_IsRefused()
    {
        // Arrange — refused at the border, rather than making the Composer throw later.
        await using ApiFactory api = await NewApiAsync();
        (JobEntity verify, _) = await api.SeedVerificationAsync();
        using HttpClient worker = api.Worker();
        ClaimedJobDto claimed = await worker.ClaimAsync();

        // Act
        HttpResponseMessage response = await worker.ReportAsync(claimed, claimed.Verified(TicketAt(812m), TicketAt(880m, USD)));

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await api.TicketsOfAsync(verify.Id)).Should().BeEmpty();
        (await api.JobAsync(verify.Id)).Status.Should().Be(JobStatus.Claimed);
    }

    [Fact]
    public async Task Result_TicketsForASearchJob_AreRefused()
    {
        // Arrange — a results page gives sightings; tickets come from a booking panel only.
        await using ApiFactory api = await NewApiAsync();
        JobEntity job = await api.SeedOneSearchJobAsync();
        using HttpClient worker = api.Worker();
        ClaimedJobDto claimed = await worker.ClaimAsync();

        // Act
        HttpResponseMessage response = await worker.ReportAsync(claimed, claimed.Done() with { Tickets = [TicketAt(812m)] });

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await api.JobAsync(job.Id)).Status.Should().Be(JobStatus.Claimed);
    }

    // —————————————————————— FAILED, DEGRADED ——————————————————————

    [Fact]
    public async Task Result_FailedThreeTimes_IsRetriedThenAbandoned()
    {
        // Arrange
        await using ApiFactory api = await NewApiAsync();
        JobEntity job = await api.SeedOneSearchJobAsync();
        using HttpClient worker = api.Worker();
        var seen = new List<(JobStatus, int)>();

        // Act
        for (int attempt = 0; attempt < 3; attempt++)
        {
            ClaimedJobDto claimed = await worker.ClaimAsync();
            (await worker.ReportAsync(claimed, claimed.Failed())).StatusCode.Should().Be(HttpStatusCode.NoContent);
            JobEntity after = await api.JobAsync(job.Id);
            seen.Add((after.Status, after.Attempts));
        }

        // Assert — back in the queue twice, abandoned at the third failure, with its reason.
        seen.Should().Equal((JobStatus.Queued, 1), (JobStatus.Queued, 2), (JobStatus.Abandoned, 3));
        (await api.JobAsync(job.Id)).FailureReason.Should().Be("page did not load");
    }

    [Fact]
    public async Task Result_FailedWithoutAReason_IsRefused()
    {
        // Arrange
        await using ApiFactory api = await NewApiAsync();
        JobEntity job = await api.SeedOneSearchJobAsync();
        using HttpClient worker = api.Worker();
        ClaimedJobDto claimed = await worker.ClaimAsync();

        // Act
        HttpResponseMessage response = await worker.ReportAsync(claimed, claimed.Failed() with { Reason = null });

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await api.JobAsync(job.Id)).Attempts.Should().Be(0);
    }

    [Fact]
    public async Task Result_Degraded_RequeuesTheJobWithoutCountingAnAttempt()
    {
        // Arrange — the page was Google's degraded regime: nothing was measured, nothing failed.
        await using ApiFactory api = await NewApiAsync();
        JobEntity job = await api.SeedOneSearchJobAsync();
        using HttpClient worker = api.Worker();
        ClaimedJobDto claimed = await worker.ClaimAsync();

        // Act
        HttpResponseMessage response = await worker.ReportAsync(claimed, new ResultRequest(WorkerContract.Version, claimed.LeaseId, ResultStatus.Degraded));

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        JobEntity after = await api.JobAsync(job.Id);
        after.Status.Should().Be(JobStatus.Queued);
        after.Attempts.Should().Be(0);
    }

    // —————————————————————— ONCE ——————————————————————

    [Fact]
    public async Task Result_DonePostedTwice_RecordsOneSetOfSightings()
    {
        // Arrange — the worker retries after a network cut that swallowed the first answer.
        await using ApiFactory api = await NewApiAsync();
        JobEntity job = await api.SeedOneSearchJobAsync();
        using HttpClient worker = api.Worker();
        ClaimedJobDto claimed = await worker.ClaimAsync();
        await worker.ReportAsync(claimed, claimed.Done(Sighting(600m), Sighting(700m)));

        // Act
        HttpResponseMessage again = await worker.ReportAsync(claimed, claimed.Done(Sighting(600m), Sighting(700m)));

        // Assert — accepted, so that the worker moves on; applied once.
        again.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await api.SightingsOfAsync(job.Id)).Should().HaveCount(2);
    }

    [Fact]
    public async Task Result_FailedPostedTwice_CountsOneAttempt()
    {
        // Arrange — the failure put the job back in the queue; the repeat must not count again.
        await using ApiFactory api = await NewApiAsync();
        JobEntity job = await api.SeedOneSearchJobAsync();
        using HttpClient worker = api.Worker();
        ClaimedJobDto claimed = await worker.ClaimAsync();
        await worker.ReportAsync(claimed, claimed.Failed());

        // Act
        HttpResponseMessage again = await worker.ReportAsync(claimed, claimed.Failed());

        // Assert
        again.StatusCode.Should().Be(HttpStatusCode.NoContent);
        JobEntity after = await api.JobAsync(job.Id);
        after.Attempts.Should().Be(1);
        after.Status.Should().Be(JobStatus.Queued);
    }

    [Fact]
    public async Task Result_UnderALeaseThatWasTakenBack_IsAConflict_AndChangesNothing()
    {
        // Arrange — the worker came back after its lease expired; the job is claimed again.
        await using ApiFactory api = await NewApiAsync();
        JobEntity job = await api.SeedOneSearchJobAsync();
        using HttpClient worker = api.Worker();
        ClaimedJobDto stale = await worker.ClaimAsync();
        await api.LeaseUntilAsync(job.Id, api.Now().AddSeconds(-1));
        await worker.ClaimAsync();

        // Act
        HttpResponseMessage response = await worker.ReportAsync(stale, stale.Done(Sighting(600m)));

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await api.JobAsync(job.Id)).Status.Should().Be(JobStatus.Claimed);
        (await api.SightingsOfAsync(job.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task Result_OfAnUnknownJob_IsNotFound()
    {
        // Arrange
        await using ApiFactory api = await NewApiAsync();
        using HttpClient worker = api.Worker();

        // Act
        HttpResponseMessage response = await worker.PostAsync(ResultOf(Guid.NewGuid()),
            new ResultRequest(WorkerContract.Version, Guid.NewGuid(), ResultStatus.Done, Sightings: []));

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
