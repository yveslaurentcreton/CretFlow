using CretFlow.Api.Access;
using CretFlow.Api.Attention;
using CretFlow.Api.Connections;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace CretFlow.Api.Data;

internal sealed class CretFlowDbContext(DbContextOptions<CretFlowDbContext> options) : IdentityUserContext<OwnerUser>(options), IUnitOfWork
{
    private const int SqliteConstraint = 19;
    private const int SqliteConstraintPrimaryKey = 1555;
    private const int SqliteConstraintUnique = 2067;

    public DbSet<InstanceLease> InstanceLeases => Set<InstanceLease>();

    public DbSet<Connection> Connections => Set<Connection>();

    public DbSet<PendingAuthorization> PendingAuthorizations => Set<PendingAuthorization>();

    public DbSet<AttentionItem> AttentionItems => Set<AttentionItem>();

    public DbSet<Flow> Flows => Set<Flow>();

    public DbSet<FlowVersion> FlowVersions => Set<FlowVersion>();

    public DbSet<FlowDefaults> FlowDefaults => Set<FlowDefaults>();

    public DbSet<Link> Links => Set<Link>();

    public DbSet<RemovedMirror> RemovedMirrors => Set<RemovedMirror>();

    public DbSet<RetryItem> RetryItems => Set<RetryItem>();

    public DbSet<Run> Runs => Set<Run>();

    public DbSet<RunNode> RunNodes => Set<RunNode>();

    public DbSet<RunItem> RunItems => Set<RunItem>();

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
        catch (DbUpdateException exception) when (IsEarlierFlowVersionKeptMeanwhile(exception))
        {
            throw new ConcurrentUpdateException(exception);
        }
    }

    // Two saves of one flow's definition that read the same version each keep that version under FlowVersions. The
    // later one may insert that row before its flow's version check runs, and then loses on the row's key rather than
    // on the check: the same lost race. Only a save of flows and their versions is read this way.
    private static bool IsEarlierFlowVersionKeptMeanwhile(DbUpdateException exception) =>
        exception.InnerException is SqliteException { SqliteErrorCode: SqliteConstraint, SqliteExtendedErrorCode: SqliteConstraintPrimaryKey or SqliteConstraintUnique }
        && exception.Entries.Any(entry => entry is { Entity: FlowVersion, State: EntityState.Added })
        && exception.Entries.All(entry => entry.Entity is FlowVersion or Flow);

    void IUnitOfWork.DiscardChanges() => ChangeTracker.Clear();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        AdvanceConnectionVersions();
        AdvanceFlowVersions();
        AdvanceAttentionItemVersions();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        AdvanceConnectionVersions();
        AdvanceFlowVersions();
        AdvanceAttentionItemVersions();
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

    // And for attention items (S-055): a run, a check and an answer of the owner write the same item. An item that was
    // resolved, opened again or says something else gets the next version. A change of when it was last seen alone
    // keeps the version: every writer decides on whether the item is open and on what it says, never on that time, so
    // such an update makes no other writer lose, while its own save still checks the version and loses to a change.
    private void AdvanceAttentionItemVersions()
    {
        foreach (var item in ChangeTracker.Entries<AttentionItem>().Where(entry => entry.State is EntityState.Modified))
        {
            if (item.Properties.Any(property => property.IsModified && property.Metadata.Name is not (nameof(AttentionItem.LastSeenAt) or nameof(AttentionItem.Version))))
            {
                var version = item.Property(entry => entry.Version);
                version.CurrentValue = version.OriginalValue + 1;
            }
        }
    }

    // SQLite cannot compare DateTimeOffset on the server, so time columns are UTC DateTime and read back as UTC.
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        value => value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value,
        value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
