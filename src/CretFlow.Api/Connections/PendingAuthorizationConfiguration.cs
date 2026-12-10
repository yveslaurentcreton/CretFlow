using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CretFlow.Api.Connections;

internal sealed class PendingAuthorizationConfiguration : IEntityTypeConfiguration<PendingAuthorization>
{
    private const int HashLength = 64;
    private const int RedirectUriMaximumLength = 2048;

    public void Configure(EntityTypeBuilder<PendingAuthorization> builder)
    {
        builder.ToTable("PendingAuthorizations");
        builder.HasKey(pending => pending.Id);
        builder.Property(pending => pending.Id).ValueGeneratedNever();
        builder.Property(pending => pending.StateHash).HasMaxLength(HashLength);
        builder.Property(pending => pending.BrowserBindingHash).HasMaxLength(HashLength);
        builder.Property(pending => pending.PkceVerifier).HasConversion(ConnectionColumns.ProtectedCredential);
        builder.Property(pending => pending.RedirectUri).HasMaxLength(RedirectUriMaximumLength);
        builder.Property(pending => pending.RequestedScopes).HasConversion(ConnectionColumns.Scopes, ConnectionColumns.ScopesComparer);
        builder.Property(pending => pending.ReconfiguredSettings).HasConversion(ConnectionColumns.OptionalSettings);
        builder.Property(pending => pending.ReconfiguredClientSecret).HasConversion(ConnectionColumns.ProtectedCredential);
        builder.Property(pending => pending.ReconfiguredSecretIntention).HasConversion<string>().HasMaxLength(ConnectionColumns.EnumMaximumLength);
        builder.Property(pending => pending.ReconfiguredRequiredScopes).HasConversion(ConnectionColumns.OptionalScopes, ConnectionColumns.ScopesComparer);
        builder.Property(pending => pending.Outcome).HasConversion<string>().HasMaxLength(ConnectionColumns.EnumMaximumLength);
        builder.Property(pending => pending.ProviderCode).HasMaxLength(ConnectionColumns.ProviderCodeMaximumLength);
        builder.Property(pending => pending.OAuthError).HasMaxLength(ConnectionColumns.ProviderCodeMaximumLength);
        builder.Property(pending => pending.ProviderErrorCodes).HasConversion(ConnectionColumns.ErrorCodes, ConnectionColumns.ErrorCodesComparer);
        builder.Property(pending => pending.ProviderDescription).HasMaxLength(PendingAuthorization.DescriptionMaximumLength);
        builder.Property(pending => pending.FailureReason).HasConversion<string>().HasMaxLength(ConnectionColumns.EnumMaximumLength);
        builder.Property(pending => pending.FailureDetail).HasMaxLength(PendingAuthorization.DescriptionMaximumLength);
        builder.Property(pending => pending.ProviderErrorStage).HasConversion<string>().HasMaxLength(ConnectionColumns.EnumMaximumLength);

        // The update that marks the authorization used succeeds only while it is unused, so two redirects with the
        // same state cannot both redeem the code.
        builder.Property(pending => pending.UsedAt).IsConcurrencyToken();
        builder.Ignore(pending => pending.Reconfiguration);
        builder.HasIndex(pending => pending.StateHash).IsUnique();
        builder.HasIndex(pending => pending.CreatedAt);
    }
}
