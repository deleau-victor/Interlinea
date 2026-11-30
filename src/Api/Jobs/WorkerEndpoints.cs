using Api.CircuitBreaker;
using Api.Orchestration;
using Api.Persistence;
using Api.Security;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Api.Jobs;

/// <summary>
/// The worker's routes. The worker only ever calls out: it claims a job, reports its progress,
/// posts its result, and says whether its Google session is alive. The Api never calls it.
/// </summary>
internal static class WorkerEndpoints
{
    public static IEndpointRouteBuilder MapWorkerEndpoints(this IEndpointRouteBuilder routes)
    {
        RouteGroupBuilder worker = routes.MapGroup("/worker").RequireAuthorization(ApiTokensHandler.WorkerPolicy);
        worker.MapPost("/jobs/claim", ClaimAsync);
        worker.MapPost("/jobs/{id:guid}/progress", ProgressAsync);
        worker.MapPost("/jobs/{id:guid}/result", ResultAsync);
        worker.MapPost("/session", SessionAsync);
        return routes;
    }

    private static ProblemHttpResult? Unsupported(int contract) =>
        contract == WorkerContract.Version
            ? null
            : TypedResults.Problem(
                $"Contract version {contract} is not spoken here; this Api speaks version {WorkerContract.Version}.",
                statusCode: StatusCodes.Status400BadRequest, title: "Unsupported contract");

    /// <summary>The next job, or 204 when none came while the claim waited.</summary>
    private static async Task<Results<Ok<ClaimedJobDto>, NoContent, ProblemHttpResult>> ClaimAsync(
        ClaimRequest request, JobQueue queue, CancellationToken cancellation)
    {
        if (Unsupported(request.Contract) is { } refused)
            return refused;

        return await queue.ClaimAsync(cancellation) is { } job
            ? TypedResults.Ok(await queue.DescribeAsync(job, cancellation))
            : TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, NotFound, Conflict, ProblemHttpResult>> ProgressAsync(
        Guid id, ProgressRequest request, JobQueue queue, CancellationToken cancellation)
    {
        if (Unsupported(request.Contract) is { } refused)
            return refused;

        return await queue.ExtendAsync(id, request.LeaseId, cancellation) switch
        {
            LeaseOutcome.Applied => TypedResults.NoContent(),
            LeaseOutcome.NotFound => TypedResults.NotFound(),
            _ => TypedResults.Conflict(),
        };
    }

    /// <remarks>
    /// The search moves on after the result is committed, and again on a repeated result: if
    /// the first post failed past its commit, the worker's retry is what finishes the phase.
    /// </remarks>
    private static async Task<Results<NoContent, NotFound, Conflict, ProblemHttpResult>> ResultAsync(
        Guid id, ResultRequest request, JobQueue queue, SearchOrchestrator orchestrator, CancellationToken cancellation)
    {
        if (Unsupported(request.Contract) is { } refused)
            return refused;

        ResultOutcome outcome = await queue.ApplyAsync(id, request, cancellation);
        if (outcome.SearchId is { } searchId)
            await orchestrator.AdvanceAsync(searchId, cancellation);

        return outcome.Outcome switch
        {
            LeaseOutcome.Applied or LeaseOutcome.AlreadyApplied => TypedResults.NoContent(),
            LeaseOutcome.NotFound => TypedResults.NotFound(),
            LeaseOutcome.Stale => TypedResults.Conflict(),
            _ => TypedResults.Problem(outcome.Problem, statusCode: StatusCodes.Status400BadRequest, title: "Result refused"),
        };
    }

    /// <summary>The last state of the Google session the worker reported. What it pauses comes with the circuit breaker.</summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> SessionAsync(
        SessionRequest request, InterlineaDbContext db, TimeProvider clock, CancellationToken cancellation)
    {
        if (Unsupported(request.Contract) is { } refused)
            return refused;

        WorkerSessionEntity? session = await db.WorkerSession.SingleOrDefaultAsync(cancellation);
        if (session is null)
        {
            session = new WorkerSessionEntity();
            db.WorkerSession.Add(session);
        }

        session.State = request.State;
        session.ReportedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(cancellation);
        return TypedResults.NoContent();
    }
}
