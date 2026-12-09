using CretFlow.Api.Access;
using CretFlow.Api.Connections;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace CretFlow.Api.Data;

internal sealed class CretFlowDbContext(DbContextOptions<CretFlowDbContext> options) : IdentityUserContext<OwnerUser>(options), IUnitOfWork
{
    public DbSet<InstanceLease> InstanceLeases => Set<InstanceLease>();

    public DbSet<Connection> Connections => Set<Connection>();

    public DbSet<PendingAuthorization> PendingAuthorizations => Set<PendingAuthorization>();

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

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Identity maps its own tables first; the owner's own columns are in OwnerUserConfiguration.
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CretFlowDbContext).Assembly);
    }

    // SQLite cannot compare DateTimeOffset on the server, so time columns are UTC DateTime and read back as UTC.
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        value => value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value,
        value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
