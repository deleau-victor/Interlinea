using Api.Contracts;
using Api.Currencies;
using Api.Jobs;
using Api.Persistence;
using Api.Searches;
using Domain.Fares;
using Domain.Reference.Airports;
using Domain.Search;
using Domain.Search.Composition;
using Domain.Search.Offers;
using Domain.Search.Planning;
using Domain.Search.Ranking;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;

namespace Api.Orchestration;

/// <summary>
/// Moves a direct search on, once every job of its current phase is over:
/// read pages → the best sightings to verify → verified tickets → ranked offers.
/// </summary>
/// <remarks>
/// Called after each result. The search row is locked for the whole step: the last two results
/// of a phase may come back at once, and only one of them must queue the next phase.
/// </remarks>
internal sealed class SearchOrchestrator(
    InterlineaDbContext db,
    TimeProvider clock,
    IOptions<SearchRulesOptions> rules,
    AirportCatalog airports,
    ExchangeRatesSource rates)
{
    private SearchRulesOptions Rules => rules.Value;

    public async Task AdvanceAsync(Guid searchId, CancellationToken cancellation)
    {
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(cancellation);
        List<SearchEntity> found = await db.Searches.FromSql($"""SELECT * FROM "Searches" WHERE "Id" = {searchId} FOR UPDATE""")
            .ToListAsync(cancellation);
        if (found is not [SearchEntity search] || search.Status is SearchStatus.Completed or SearchStatus.Failed)
            return;

        JobKind kind = search.Phase == SearchPhase.Search ? JobKind.Search : JobKind.Verify;
        List<JobStatus> phase = await db.Jobs.Where(job => job.SearchId == searchId && job.Kind == kind)
            .Select(job => job.Status).ToListAsync(cancellation);
        if (phase.Any(status => status is JobStatus.Queued or JobStatus.Claimed))
            return;

        SearchRequest request = ContractJson.Deserialize<SearchCriteriaDto>(search.Criteria).ToDomain(search.CreatedAt);
        if (!phase.Contains(JobStatus.Done))
            Finish(search, SearchStatus.Failed);
        else if (search.Phase == SearchPhase.Search)
            await QueueVerificationsAsync(search, request, cancellation);
        else
            await RankOffersAsync(search, request, cancellation);

        await db.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
    }

    /// <summary>
    /// The sightings with the best provisional score get their booking panel read; with none
    /// sold as a single ticket, the search is over, without offers.
    /// </summary>
    private async Task QueueVerificationsAsync(SearchEntity search, SearchRequest request, CancellationToken cancellation)
    {
        List<(SightingEntity Entity, SightingDto Shown)> singleTickets = [.. (await db.Sightings.Where(s => s.SearchId == search.Id).ToListAsync(cancellation))
            .Select(entity => (Entity: entity, Shown: ContractJson.Deserialize<SightingDto>(entity.Body)))
            .Where(read => !read.Shown.SelfTransfer)];
        if (singleTickets.Count == 0)
        {
            Finish(search, SearchStatus.Completed);
            return;
        }

        // By reference: two sightings of the same flights at the same price are still two rows.
        var entityOf = singleTickets.ToDictionary<(SightingEntity Entity, SightingDto Shown), PriceSighting, SightingEntity>(
            read => read.Shown.ToDomain(airports), read => read.Entity, ReferenceEqualityComparer.Instance);
        IReadOnlyList<PriceSighting> ranked = RankerIn(request.Currency).RankSightings(entityOf.Keys);

        DateTimeOffset now = clock.GetUtcNow();
        db.Jobs.AddRange(ranked.Take(Rules.VerifyTopN).Select(sighting => entityOf[sighting]).Select(sighting => new JobEntity
        {
            Id = Guid.NewGuid(),
            SearchId = search.Id,
            Kind = JobKind.Verify,
            Payload = sighting.Body,
            SightingId = sighting.Id,
            Status = JobStatus.Queued,
            CreatedAt = now,
        }));
        search.Phase = SearchPhase.Verify;
    }

    /// <summary>
    /// The verified tickets, composed into single-ticket offers and ranked against the shortest
    /// trip of every sighting: the direct may be among the sightings left unverified.
    /// </summary>
    private async Task RankOffersAsync(SearchEntity search, SearchRequest request, CancellationToken cancellation)
    {
        IReadOnlyList<Offer> offers = new Composer(airports, Rules.Connections(), rates.Current)
            .Compose(request, await VerifiedTicketsAsync(search.Id, cancellation), plans: []);
        IReadOnlyList<RankedOffer> ranked = RankerIn(request.Currency).Rank(offers, await MeasuredAsync(search.Id, cancellation));

        db.Offers.AddRange(ranked.Select((offer, index) => new OfferEntity
        {
            Id = Guid.NewGuid(),
            SearchId = search.Id,
            Rank = index + 1,
            Score = offer.Score,
            Body = ContractJson.Serialize(OfferDto.Of(index + 1, offer)),
        }));
        Finish(search, SearchStatus.Completed);
    }

    private async Task<Ticket[]> VerifiedTicketsAsync(Guid searchId, CancellationToken cancellation) =>
        [.. (await db.Tickets.Where(t => t.SearchId == searchId).ToListAsync(cancellation))
            .Select(entity => ContractJson.Deserialize<TicketDto>(entity.Body).ToDomain(entity.Id, airports))];

    /// <summary>
    /// The shortest trip each way among every sighting of the search, verified or not, sold as a
    /// single ticket: Google's own assemblies of several are not what this search composes.
    /// </summary>
    private async Task<ReferenceDurations?> MeasuredAsync(Guid searchId, CancellationToken cancellation) =>
        Ranker.Measure((await db.Sightings.Where(s => s.SearchId == searchId).Select(s => s.Body).ToListAsync(cancellation))
            .Select(ContractJson.Deserialize<SightingDto>)
            .Where(sighting => !sighting.SelfTransfer)
            .Select(sighting => sighting.ToDomain(airports)));

    private Ranker RankerIn(CurrencyCode currency) => new(Rules.WeightsIn(currency, rates.Current));

    private void Finish(SearchEntity search, SearchStatus status)
    {
        search.Status = status;
        search.CompletedAt = clock.GetUtcNow();
    }
}
