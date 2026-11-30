using Api.CircuitBreaker;
using Api.Jobs;
using Api.Orchestration;
using Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Api.Searches;

/// <summary>Where an unfinished search stands: whether it is paused, and when it should be over.</summary>
/// <param name="Status">The stored status, or <see cref="SearchStatus.Paused"/> while the worker must take nothing.</param>
internal sealed record SearchStanding(SearchStatus Status, string? PauseReason, DateTimeOffset? ResumesAt, DateTimeOffset? EstimatedCompletionAt);

/// <remarks>
/// A pause is never written on a search: it is read from the breaker and the session at each
/// question. Nothing has to be set running again when the breaker reopens.
/// </remarks>
internal sealed class SearchProgress(InterlineaDbContext db, TimeProvider clock, Breaker breaker, IOptions<SearchRulesOptions> rules)
{
    /// <summary>The jobs whose cost is averaged, by kind: the most recent, so that the estimate follows the worker's pace.</summary>
    private const int MeasuredJobs = 20;

    public async Task<SearchStanding> StandingOfAsync(SearchEntity search, CancellationToken cancellation)
    {
        if (search.Status is SearchStatus.Completed or SearchStatus.Failed)
            return new SearchStanding(search.Status, null, null, null);

        Halt? halt = await breaker.HaltAsync(cancellation);
        DateTimeOffset? estimate = Estimation.CompletionAt(
            clock.GetUtcNow(), await LeftUntilAsync(search, cancellation), await MeasuredAsync(cancellation), halt);
        return halt is null
            ? new SearchStanding(search.Status, null, null, estimate)
            : new SearchStanding(SearchStatus.Paused, halt.Reason, halt.ResumesAt, estimate);
    }

    /// <summary>
    /// The jobs left before this search ends: its own and those of the unfinished searches asked
    /// before it, one queue served in order. A search still reading its results pages will queue
    /// booking panels it cannot count yet: the most it may queue, <c>SearchRules:VerifyTopN</c>.
    /// </summary>
    private async Task<JobsLeft> LeftUntilAsync(SearchEntity search, CancellationToken cancellation)
    {
        var open = await db.Searches
            .Where(s => (s.Status == SearchStatus.Queued || s.Status == SearchStatus.Running)
                && (s.Id == search.Id || s.CreatedAt < search.CreatedAt))
            .Select(s => new { s.Id, s.Phase })
            .ToListAsync(cancellation);
        List<Guid> ids = [.. open.Select(s => s.Id)];
        List<JobKind> pending = await db.Jobs
            .Where(job => ids.Contains(job.SearchId) && (job.Status == JobStatus.Queued || job.Status == JobStatus.Claimed))
            .Select(job => job.Kind)
            .ToListAsync(cancellation);

        int panelsToCome = rules.Value.VerifyTopN * open.Count(s => s.Phase == SearchPhase.Search);
        return new JobsLeft(pending.Count(kind => kind == JobKind.Search), pending.Count(kind => kind == JobKind.Verify) + panelsToCome);
    }

    private async Task<JobDurations> MeasuredAsync(CancellationToken cancellation) =>
        new(await AverageAsync(JobKind.Search, cancellation), await AverageAsync(JobKind.Verify, cancellation));

    /// <summary>What a done job of this kind cost, from its last claim to its result, over the latest ones.</summary>
    private async Task<TimeSpan?> AverageAsync(JobKind kind, CancellationToken cancellation)
    {
        var latest = await db.Jobs
            .Where(job => job.Kind == kind && job.Status == JobStatus.Done && job.ClaimedAt != null && job.FinishedAt != null)
            .OrderByDescending(job => job.FinishedAt)
            .Take(MeasuredJobs)
            .Select(job => new { job.ClaimedAt, job.FinishedAt })
            .ToListAsync(cancellation);
        return latest.Count == 0
            ? null
            : TimeSpan.FromTicks((long)latest.Average(job => (job.FinishedAt!.Value - job.ClaimedAt!.Value).Ticks));
    }
}
