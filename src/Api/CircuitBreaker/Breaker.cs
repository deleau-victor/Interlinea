using Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Api.CircuitBreaker;

/// <summary>
/// Whether the worker may take a job now: not while Google serves its degraded regime, not
/// while the Google session is dead. Both are read from the base at every question, never kept
/// in memory: a restarted Api must not resume scraping in the middle of a detection.
/// </summary>
internal sealed class Breaker(InterlineaDbContext db, TimeProvider clock, IOptions<BreakerOptions> options)
{
    /// <summary>
    /// Leaves Google alone for <c>CircuitBreaker:Pause</c>. Already open, it stays as it is: the
    /// pages of one detection come back degraded one after the other, and each must not push the
    /// reopening further. One statement, so that two detections at once cannot both insert the row.
    /// </summary>
    public async Task OpenAsync(CancellationToken cancellation)
    {
        DateTimeOffset now = clock.GetUtcNow();
        DateTimeOffset reopens = now + options.Value.Pause;
        int row = BreakerEntity.SingleRow;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "CircuitBreaker" ("Id", "OpenedAt", "ReopensAt") VALUES ({row}, {now}, {reopens})
            ON CONFLICT ("Id") DO UPDATE SET "OpenedAt" = EXCLUDED."OpenedAt", "ReopensAt" = EXCLUDED."ReopensAt"
            WHERE "CircuitBreaker"."ReopensAt" IS NULL OR "CircuitBreaker"."ReopensAt" <= {now}
            """, cancellation);
    }

    /// <summary>
    /// Why the worker must take nothing now; <see langword="null"/> when it may. A dead session
    /// comes first: whatever the breaker's hour, nothing resumes before a new profile.
    /// </summary>
    public async Task<Halt?> HaltAsync(CancellationToken cancellation)
    {
        WorkerSessionEntity? session = await db.WorkerSession.AsNoTracking().SingleOrDefaultAsync(cancellation);
        if (session?.State == WorkerSessionState.Expired)
            return new Halt(Halt.SessionExpired, ResumesAt: null);

        BreakerEntity? breaker = await db.Breaker.AsNoTracking().SingleOrDefaultAsync(cancellation);
        return breaker?.ReopensAt is { } reopens && reopens > clock.GetUtcNow() ? new Halt(Halt.Degraded, reopens) : null;
    }
}
