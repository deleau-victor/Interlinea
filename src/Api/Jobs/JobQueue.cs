using Api.CircuitBreaker;
using Api.Contracts;
using Api.Persistence;
using Api.Searches;
using Domain.Fares;
using Domain.Reference.Airports;
using Domain.Reference.Carriers;
using Domain.Search.Planning;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;

namespace Api.Jobs;

/// <summary>What became of a message about a claimed job.</summary>
internal enum LeaseOutcome
{
    Applied,

    /// <summary>The same result again, under the same lease: accepted, so the worker moves on, and ignored.</summary>
    AlreadyApplied,

    NotFound,

    /// <summary>The lease expired and the job was claimed again: this answer belongs to no one now.</summary>
    Stale,

    /// <summary>The message breaks the contract or a domain invariant; <see cref="ResultOutcome.Problem"/> says which.</summary>
    Refused,
}

/// <param name="SearchId">The search of the job, when the result is now part of it: applied, or applied before.</param>
internal readonly record struct ResultOutcome(LeaseOutcome Outcome, string? Problem = null, Guid? SearchId = null);

/// <summary>
/// The single queue the worker serves, first queued first served, kept in the base: a job is
/// claimed under a lease, and comes back to the queue when its lease runs out without news.
/// </summary>
internal sealed partial class JobQueue(
    InterlineaDbContext db, TimeProvider clock, IOptions<JobOptions> options, Breaker breaker,
    AirportCatalog airports, CarrierNames carriers, ILogger<JobQueue> logger)
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

    private JobOptions Options => options.Value;

    /// <summary>
    /// The oldest job free to take, leased; <see langword="null"/> when none came within
    /// <c>Jobs:ClaimWait</c>, or at once while the worker must take nothing (see <see cref="Breaker"/>).
    /// </summary>
    /// <remarks>Asked again before every attempt: a detection may come back while this claim waits.</remarks>
    public async Task<JobEntity?> ClaimAsync(CancellationToken cancellation)
    {
        DateTimeOffset deadline = clock.GetUtcNow() + Options.ClaimWait;
        while (true)
        {
            if (await breaker.HaltAsync(cancellation) is not null)
                return null;
            if (await TryClaimAsync(cancellation) is { } job)
                return job;

            TimeSpan left = deadline - clock.GetUtcNow();
            if (left <= TimeSpan.Zero)
                return null;
            await Task.Delay(left < PollInterval ? left : PollInterval, clock, cancellation);
        }
    }

    /// <remarks>
    /// <c>SKIP LOCKED</c>: a claim running at the same time passes over the row this one holds and
    /// takes the next, instead of waiting for it and then finding it gone. Within
    /// <c>Jobs:MinClaimInterval</c> of the last claim, of whatever job, nothing is taken: the claim
    /// waits as on an empty queue.
    /// </remarks>
    private async Task<JobEntity?> TryClaimAsync(CancellationToken cancellation)
    {
        DateTimeOffset now = clock.GetUtcNow();
        string queued = nameof(JobStatus.Queued);
        string claimed = nameof(JobStatus.Claimed);

        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(cancellation);
        DateTimeOffset? lastClaim = await db.Jobs.MaxAsync(job => job.ClaimedAt, cancellation);
        if (lastClaim + Options.MinClaimInterval > now)
            return null;

        List<JobEntity> next = await db.Jobs.FromSql($"""
            SELECT * FROM "Jobs"
            WHERE ("Status" = {queued} AND ("NotBefore" IS NULL OR "NotBefore" <= {now}))
               OR ("Status" = {claimed} AND "ClaimedUntil" < {now})
            ORDER BY "CreatedAt", "Id"
            LIMIT 1
            FOR UPDATE SKIP LOCKED
            """).ToListAsync(cancellation);
        if (next is not [JobEntity job])
            return null;

        job.Status = JobStatus.Claimed;
        job.LeaseId = Guid.NewGuid();
        job.ClaimedAt = now;
        job.ClaimedUntil = now + Options.LeaseDuration;
        await db.SaveChangesAsync(cancellation);
        // The first job of a search taken: the search is under way.
        await db.Searches.Where(search => search.Id == job.SearchId && search.Status == SearchStatus.Queued)
            .ExecuteUpdateAsync(set => set.SetProperty(search => search.Status, SearchStatus.Running), cancellation);
        await transaction.CommitAsync(cancellation);
        return job;
    }

    /// <summary>
    /// The job as the worker receives it: what to read, and in which currency. A verification
    /// also carries the query of the page its sighting was read on: the sighting shows the way
    /// out alone, and the worker needs the way back's date to find the returns, then the panel.
    /// </summary>
    public async Task<ClaimedJobDto> DescribeAsync(JobEntity job, CancellationToken cancellation) =>
        new(WorkerContract.Version, job.Id, job.LeaseId ?? throw new InvalidOperationException($"Job {job.Id} is not leased."),
            job.Kind, (await CurrencyOfAsync(job.SearchId, cancellation)).Value,
            ContractJson.Deserialize<PriceQueryDto>(job.Kind == JobKind.Search ? job.Payload : await QueryReadAsync(job, cancellation)),
            job.Kind == JobKind.Verify ? ContractJson.Deserialize<SightingDto>(job.Payload) : null);

    /// <summary>The query of the search job whose page showed the sighting a verification checks.</summary>
    private async Task<string> QueryReadAsync(JobEntity verification, CancellationToken cancellation)
    {
        Guid sightingId = verification.SightingId ?? throw new InvalidOperationException($"Verification job {verification.Id} names no sighting.");
        return await db.Sightings.Where(sighting => sighting.Id == sightingId)
            .Join(db.Jobs, sighting => sighting.JobId, read => read.Id, (_, read) => read.Payload)
            .SingleOrDefaultAsync(cancellation)
            ?? throw new InvalidOperationException($"The sighting {sightingId} of verification job {verification.Id} was read on no known page.");
    }

    /// <summary>The worker is still on it: the lease runs again from now.</summary>
    public async Task<LeaseOutcome> ExtendAsync(Guid jobId, Guid leaseId, CancellationToken cancellation)
    {
        DateTimeOffset until = clock.GetUtcNow() + Options.LeaseDuration;
        int extended = await db.Jobs
            .Where(job => job.Id == jobId && job.LeaseId == leaseId && job.Status == JobStatus.Claimed)
            .ExecuteUpdateAsync(set => set.SetProperty(job => job.ClaimedUntil, until), cancellation);
        return extended == 1 ? LeaseOutcome.Applied
            : await db.Jobs.AnyAsync(job => job.Id == jobId, cancellation) ? LeaseOutcome.Stale
            : LeaseOutcome.NotFound;
    }

    /// <summary>
    /// Applies a result to the job it answers, once. The row stays locked while the result is
    /// recorded, so that the same answer posted twice at once is not recorded twice either.
    /// </summary>
    public async Task<ResultOutcome> ApplyAsync(Guid jobId, ResultRequest result, CancellationToken cancellation)
    {
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(cancellation);
        List<JobEntity> found = await db.Jobs.FromSql($"""SELECT * FROM "Jobs" WHERE "Id" = {jobId} FOR UPDATE""")
            .ToListAsync(cancellation);
        if (found is not [JobEntity job])
            return new(LeaseOutcome.NotFound);
        if (job.LeaseId != result.LeaseId)
            return new(LeaseOutcome.Stale);
        if (job.Status != JobStatus.Claimed)
            return new(LeaseOutcome.AlreadyApplied, SearchId: job.SearchId);

        string? problem = result.Status switch
        {
            ResultStatus.Done => await RecordAsync(job, result, cancellation),
            ResultStatus.Failed => CountFailure(job, result.Reason),
            ResultStatus.Degraded => await DegradeAsync(job, cancellation),
            _ => $"Unknown result status {result.Status}.",
        };
        if (problem is not null)
            return new(LeaseOutcome.Refused, problem);

        await db.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return new(LeaseOutcome.Applied, SearchId: job.SearchId);
    }

    private string? CountFailure(JobEntity job, string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return "A failed result says why the job could not be measured.";

        job.Attempts++;
        job.FailureReason = reason;
        job.Status = job.Attempts >= Options.MaxAttempts ? JobStatus.Abandoned : JobStatus.Queued;
        job.NotBefore = clock.GetUtcNow() + Options.RetryDelay;
        if (job.Status == JobStatus.Abandoned)
            job.FinishedAt = clock.GetUtcNow();
        return null;
    }

    /// <summary>Google served its degraded regime: the job goes back to the queue, and the breaker opens.</summary>
    private async Task<string?> DegradeAsync(JobEntity job, CancellationToken cancellation)
    {
        job.Status = JobStatus.Queued;
        await breaker.OpenAsync(cancellation);
        return null;
    }

    /// <summary>
    /// Records what a done job read, all or nothing. A price in another currency than the
    /// search's is refused here: the Composer would throw on it later, far from its cause.
    /// </summary>
    private async Task<string?> RecordAsync(JobEntity job, ResultRequest result, CancellationToken cancellation)
    {
        CurrencyCode currency = await CurrencyOfAsync(job.SearchId, cancellation);
        DateTimeOffset now = clock.GetUtcNow();
        try
        {
            return job.Kind == JobKind.Search
                ? RecordSightings(job, result, currency, now)
                : RecordTickets(job, result, currency, now);
        }
        catch (Exception refused) when (refused is ArgumentException or FormatException)
        {
            return refused.Message;
        }
    }

    private string? RecordSightings(JobEntity job, ResultRequest result, CurrencyCode currency, DateTimeOffset now)
    {
        if (result.Tickets is not null)
            return "A search job reads a results page: it reports sightings, not tickets.";
        if (result.Sightings is null)
            return "A search job that was read reports its sightings: an empty list when Google has no flight.";

        var sightings = new List<SightingEntity>();
        foreach (SightingDto shown in result.Sightings)
        {
            SightingDto read = shown.Journeys is null ? shown : shown with { Journeys = Operated(shown.Journeys) };
            if (Placed(job, () => read.ToDomain(airports)) is not { } sighting)
                continue;
            if (sighting.Price.Currency != currency)
                return $"A sighting in {sighting.Price.Currency} for a search in {currency}.";
            sightings.Add(new SightingEntity
            {
                Id = Guid.NewGuid(),
                JobId = job.Id,
                SearchId = job.SearchId,
                Body = ContractJson.Serialize(SightingDto.Of(sighting) with { SelfTransfer = read.SelfTransfer }),
                ObservedAt = now,
            });
        }

        db.Sightings.AddRange(sightings);
        job.Status = JobStatus.Done;
        job.FinishedAt = now;
        return null;
    }

    private string? RecordTickets(JobEntity job, ResultRequest result, CurrencyCode currency, DateTimeOffset now)
    {
        if (result.Sightings is not null)
            return "A verification job reads a booking panel: it reports tickets, not sightings.";
        if (result.Tickets is null)
            return "A verification job that was read reports its tickets: an empty list when the panel offered none.";

        Guid sightingId = job.SightingId ?? throw new InvalidOperationException($"Verification job {job.Id} names no sighting.");
        var tickets = new List<TicketEntity>();
        foreach (TicketDto sold in result.Tickets)
        {
            var id = Guid.NewGuid();
            TicketDto read = sold.Journeys is null ? sold : sold with { Journeys = Operated(sold.Journeys) };
            if (Placed(job, () => read.ToDomain(id, airports)) is not { } ticket)
                continue;
            if (ticket.Price.Currency != currency)
                return $"A ticket in {ticket.Price.Currency} for a search in {currency}.";
            tickets.Add(new TicketEntity
            {
                Id = id,
                JobId = job.Id,
                SearchId = job.SearchId,
                SightingId = sightingId,
                Body = ContractJson.Serialize(TicketDto.Of(ticket)),
                ObservedAt = ticket.ObservedAt,
            });
        }

        db.Tickets.AddRange(tickets);
        job.Status = JobStatus.Done;
        job.FinishedAt = now;
        return null;
    }

    /// <summary>
    /// The flights read, placed in time by the airport catalog; <see langword="null"/> when one of
    /// their airports is unknown to it, which costs this price alone, not the whole page.
    /// </summary>
    private T? Placed<T>(JobEntity job, Func<T> convert) where T : class
    {
        try
        {
            return convert();
        }
        catch (KeyNotFoundException unknown)
        {
            LogUnknownAirport(logger, job.Id, unknown.Message);
            return null;
        }
    }

    private List<JourneyDto> Operated(IReadOnlyList<JourneyDto> journeys) =>
        [.. journeys.Select(journey => journey.Segments is null ? journey : journey with { Segments = [.. journey.Segments.Select(Operated)] })];

    /// <summary>
    /// The carrier flying the segment: the one Google names, by its code on the day of the flight;
    /// the carrier selling it when Google names none, or one the reference data does not know.
    /// </summary>
    private SegmentDto Operated(SegmentDto segment)
    {
        if (segment.OperatedBy is not { } name)
            return segment;
        if (carriers.TryResolve(name, DateOnly.FromDateTime(segment.DepartureLocal), out CarrierCode code))
            return segment with { OperatingCarrier = code.Value };

        LogUnknownOperator(logger, segment.Designator, name, segment.OperatingCarrier);
        return segment;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Job {JobId}: a price left out, {Reason}")]
    private static partial void LogUnknownAirport(ILogger logger, Guid jobId, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Designator} is operated by {Name}, a name no carrier bears alone that day: kept as {Carrier}; an alias in ReferenceData:CarrierAliases would place it")]
    private static partial void LogUnknownOperator(ILogger logger, string designator, string name, string carrier);

    private async Task<CurrencyCode> CurrencyOfAsync(Guid searchId, CancellationToken cancellation)
    {
        string criteria = await db.Searches.Where(search => search.Id == searchId)
            .Select(search => search.Criteria).SingleAsync(cancellation);
        return new CurrencyCode(ContractJson.Deserialize<SearchCriteriaDto>(criteria).Currency);
    }
}
