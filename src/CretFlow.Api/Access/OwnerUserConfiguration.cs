using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CretFlow.Api.Access;

internal sealed class OwnerUserConfiguration : IEntityTypeConfiguration<OwnerUser>
{
    public void Configure(EntityTypeBuilder<OwnerUser> builder) =>
        builder.Property(owner => owner.DisplayName).HasMaxLength(OwnerUser.DisplayNameMaximumLength).IsRequired();
}
