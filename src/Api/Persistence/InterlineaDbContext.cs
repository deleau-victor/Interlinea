using Api.CircuitBreaker;
using Api.Jobs;
using Api.Searches;
using Microsoft.EntityFrameworkCore;

namespace Api.Persistence;

/// <summary>The Api's own schema: the worker never touches the base.</summary>
internal sealed class InterlineaDbContext(DbContextOptions<InterlineaDbContext> options) : DbContext(options)
{
    public DbSet<SearchEntity> Searches => Set<SearchEntity>();
    public DbSet<JobEntity> Jobs => Set<JobEntity>();
    public DbSet<SightingEntity> Sightings => Set<SightingEntity>();
    public DbSet<TicketEntity> Tickets => Set<TicketEntity>();
    public DbSet<OfferEntity> Offers => Set<OfferEntity>();
    public DbSet<BreakerEntity> Breaker => Set<BreakerEntity>();
    public DbSet<WorkerSessionEntity> WorkerSession => Set<WorkerSessionEntity>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<SearchEntity>(search =>
        {
            search.Property(s => s.Criteria).HasColumnType("jsonb");
            search.Property(s => s.Status).HasConversion<string>();
            search.Property(s => s.Phase).HasConversion<string>();
        });

        model.Entity<JobEntity>(job =>
        {
            job.Property(j => j.Payload).HasColumnType("jsonb");
            job.Property(j => j.Kind).HasConversion<string>();
            job.Property(j => j.Status).HasConversion<string>();
            job.HasIndex(j => new { j.Status, j.CreatedAt });
            job.HasIndex(j => j.SearchId);
            job.HasOne<SearchEntity>().WithMany().HasForeignKey(j => j.SearchId);
        });

        model.Entity<SightingEntity>(sighting =>
        {
            sighting.Property(s => s.Body).HasColumnType("jsonb");
            sighting.HasIndex(s => s.SearchId);
            sighting.HasOne<JobEntity>().WithMany().HasForeignKey(s => s.JobId);
        });

        model.Entity<TicketEntity>(ticket =>
        {
            ticket.Property(t => t.Body).HasColumnType("jsonb");
            ticket.HasIndex(t => t.SearchId);
            ticket.HasOne<JobEntity>().WithMany().HasForeignKey(t => t.JobId);
            ticket.HasOne<SightingEntity>().WithMany().HasForeignKey(t => t.SightingId);
        });

        model.Entity<OfferEntity>(offer =>
        {
            offer.Property(o => o.Body).HasColumnType("jsonb");
            offer.HasIndex(o => new { o.SearchId, o.Rank }).IsUnique();
            offer.HasOne<SearchEntity>().WithMany().HasForeignKey(o => o.SearchId);
        });

        model.Entity<BreakerEntity>().ToTable("CircuitBreaker");
        model.Entity<WorkerSessionEntity>(session =>
        {
            session.ToTable("WorkerSession");
            session.Property(s => s.State).HasConversion<string>();
        });
    }
}
