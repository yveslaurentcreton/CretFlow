using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace CretFlow.Api.Data;

internal sealed class CretFlowDbContext(DbContextOptions<CretFlowDbContext> options) : DbContext(options), IUnitOfWork
{
    public DbSet<InstanceLease> InstanceLeases => Set<InstanceLease>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CretFlowDbContext).Assembly);

    // SQLite cannot compare DateTimeOffset on the server, so time columns are UTC DateTime and read back as UTC.
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        value => value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value,
        value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
