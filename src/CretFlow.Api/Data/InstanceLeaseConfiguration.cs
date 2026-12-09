using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CretFlow.Api.Data;

internal sealed class InstanceLeaseConfiguration : IEntityTypeConfiguration<InstanceLease>
{
    public void Configure(EntityTypeBuilder<InstanceLease> builder)
    {
        builder.ToTable("InstanceLease");
        builder.HasKey(lease => lease.Id);
        builder.Property(lease => lease.Id).ValueGeneratedNever();
        builder.Property(lease => lease.Holder).HasMaxLength(64);
        builder.HasData(new { Id = InstanceLease.SingleRowId, Holder = "", ExpiresAtUtc = DateTime.UnixEpoch });
    }
}
