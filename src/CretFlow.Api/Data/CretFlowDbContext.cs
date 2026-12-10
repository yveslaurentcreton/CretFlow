using CretFlow.Api.Access;
using CretFlow.Api.Attention;
using CretFlow.Api.Connections;
using CretFlow.Api.Flows;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace CretFlow.Api.Data;

internal sealed class CretFlowDbContext(DbContextOptions<CretFlowDbContext> options) : IdentityUserContext<OwnerUser>(options), IUnitOfWork
{
    public DbSet<InstanceLease> InstanceLeases => Set<InstanceLease>();

    public DbSet<Connection> Connections => Set<Connection>();

    public DbSet<PendingAuthorization> PendingAuthorizations => Set<PendingAuthorization>();

    public DbSet<AttentionItem> AttentionItems => Set<AttentionItem>();

    public DbSet<Flow> Flows => Set<Flow>();

    public DbSet<FlowVersion> FlowVersions => Set<FlowVersion>();

    public DbSet<FlowDefaults> FlowDefaults => Set<FlowDefaults>();

    async Task<int> IUnitOfWork.SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new ConcurrentUpdateException(exception);
        }
    }

    void IUnitOfWork.DiscardChanges() => ChangeTracker.Clear();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        AdvanceConnectionVersions();
        AdvanceFlowVersions();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        AdvanceConnectionVersions();
        AdvanceFlowVersions();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Identity maps its own tables first; the owner's own columns are in OwnerUserConfiguration.
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CretFlowDbContext).Assembly);
    }

    // A connection that changed, or whose calendars changed, gets the next version; the update then checks the version
    // it was read with, so a writer that read it before another writer's save loses instead of overwriting.
    private void AdvanceConnectionVersions()
    {
        ChangeTracker.DetectChanges();
        var connections = ChangeTracker.Entries<Connection>().ToList();
        var changed = connections.Where(entry => entry.State is EntityState.Modified).Select(entry => entry.Entity).ToHashSet();
        foreach (var calendar in ChangeTracker.Entries<ConnectionCalendar>().Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            var connectionId = calendar.Property("ConnectionId");
            var ownerId = (Guid)(calendar.State is EntityState.Deleted ? connectionId.OriginalValue : connectionId.CurrentValue)!;
            if (connections.Find(entry => entry.Entity.Id == ownerId) is { State: EntityState.Unchanged or EntityState.Modified } owner)
            {
                changed.Add(owner.Entity);
            }
        }

        foreach (var connection in changed)
        {
            var version = Entry(connection).Property(entry => entry.Version);
            version.CurrentValue = version.OriginalValue + 1;
        }
    }

    // The same for flows: a definition save, a run's record and a pause by the executor each lose to a save since.
    private void AdvanceFlowVersions()
    {
        foreach (var flow in ChangeTracker.Entries<Flow>().Where(entry => entry.State is EntityState.Modified))
        {
            var version = flow.Property(entry => entry.Version);
            version.CurrentValue = version.OriginalValue + 1;
        }
    }

    // SQLite cannot compare DateTimeOffset on the server, so time columns are UTC DateTime and read back as UTC.
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        value => value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value,
        value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
