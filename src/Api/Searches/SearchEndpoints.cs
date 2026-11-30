using Api.Contracts;
using Api.Currencies;
using Api.Jobs;
using Api.Orchestration;
using Api.Persistence;
using Api.Security;
using Domain.Search;
using Domain.Search.Planning;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Api.Searches;

internal static class SearchEndpoints
{
    public static IEndpointRouteBuilder MapSearchEndpoints(this IEndpointRouteBuilder routes)
    {
        RouteGroupBuilder searches = routes.MapGroup("/searches").RequireAuthorization(ApiTokensHandler.UserPolicy);
        searches.MapPost("/", StartAsync);
        searches.MapGet("/{id:guid}", StatusAsync);
        return routes;
    }

    /// <summary>
    /// Accepts a search and queues one job per direct trip it asks for. The answer comes at once:
    /// the search itself takes as long as the worker's pace allows.
    /// </summary>
    private static async Task<Results<Accepted<SearchStartedDto>, ProblemHttpResult>> StartAsync(
        SearchCriteriaDto criteria, InterlineaDbContext db, TimeProvider clock, ExchangeRatesSource rates,
        IOptions<SearchRulesOptions> rules, CancellationToken cancellation)
    {
        DateTimeOffset now = clock.GetUtcNow();
        SearchRequest request;
        try
        {
            request = criteria.ToDomain(now);
        }
        catch (ArgumentException refused)
        {
            return TypedResults.Problem(refused.Message, statusCode: StatusCodes.Status400BadRequest, title: "Search refused");
        }

        // Refused now rather than once every page is read: the ranking needs a rate to this currency.
        if (rates.FetchedAt is null)
            await rates.RefreshIfStaleAsync(cancellation);
        if (!rules.Value.CanPriceIn(request.Currency, rates.Current))
            return TypedResults.Problem(
                $"No exchange rate from {rules.Value.Currency} to {request.Currency} today: a search in it cannot be ranked.",
                statusCode: StatusCodes.Status400BadRequest, title: "Search refused");

        var search = new SearchEntity
        {
            Id = Guid.NewGuid(),
            Criteria = ContractJson.Serialize(SearchCriteriaDto.Of(request)),
            Status = SearchStatus.Queued,
            Phase = SearchPhase.Search,
            CreatedAt = now,
        };
        db.Searches.Add(search);
        db.Jobs.AddRange(Planner.DirectQueries(request).Select(query => new JobEntity
        {
            Id = Guid.NewGuid(),
            SearchId = search.Id,
            Kind = JobKind.Search,
            Payload = ContractJson.Serialize(PriceQueryDto.Of(query)),
            Status = JobStatus.Queued,
            CreatedAt = now,
        }));
        await db.SaveChangesAsync(cancellation);

        return TypedResults.Accepted($"/searches/{search.Id}", new SearchStartedDto(search.Id));
    }

    private static async Task<Results<Ok<SearchStatusDto>, NotFound>> StatusAsync(
        Guid id, InterlineaDbContext db, SearchProgress progress, CancellationToken cancellation)
    {
        SearchEntity? search = await db.Searches.SingleOrDefaultAsync(s => s.Id == id, cancellation);
        if (search is null)
            return TypedResults.NotFound();

        int planned = await db.Jobs.CountAsync(job => job.SearchId == id, cancellation);
        int done = await db.Jobs.CountAsync(
            job => job.SearchId == id && (job.Status == JobStatus.Done || job.Status == JobStatus.Abandoned), cancellation);
        List<string> offers = await db.Offers.Where(offer => offer.SearchId == id).OrderBy(offer => offer.Rank)
            .Select(offer => offer.Body).ToListAsync(cancellation);

        SearchStanding standing = await progress.StandingOfAsync(search, cancellation);
        return TypedResults.Ok(new SearchStatusDto(
            search.Id, standing.Status, search.Phase, new ProgressDto(done, planned),
            standing.EstimatedCompletionAt, standing.ResumesAt, standing.PauseReason,
            [.. offers.Select(ContractJson.Deserialize<OfferDto>)]));
    }
}

internal sealed record SearchStartedDto(Guid Id);
