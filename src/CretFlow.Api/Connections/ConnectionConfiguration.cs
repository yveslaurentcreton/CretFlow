using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CretFlow.Api.Connections;

internal sealed class ConnectionConfiguration : IEntityTypeConfiguration<Connection>
{
    public void Configure(EntityTypeBuilder<Connection> builder)
    {
        builder.ToTable("Connections");
        builder.HasKey(connection => connection.Id);
        builder.Property(connection => connection.Id).ValueGeneratedNever();
        builder.Property(connection => connection.Provider).HasMaxLength(ConnectionColumns.ProviderMaximumLength);
        builder.Property(connection => connection.Label).HasMaxLength(Connection.LabelMaximumLength);
        builder.Property(connection => connection.NormalizedLabel).HasMaxLength(Connection.LabelMaximumLength);
        builder.Property(connection => connection.ClientId).HasMaxLength(ConnectionColumns.ClientIdMaximumLength);
        builder.Property(connection => connection.TenantId).HasMaxLength(ConnectionColumns.TenantIdMaximumLength);
        builder.Property(connection => connection.Shape).HasConversion<string>().HasMaxLength(ConnectionColumns.EnumMaximumLength);
        builder.Property(connection => connection.CalendarAccess).HasConversion<string>().HasMaxLength(ConnectionColumns.EnumMaximumLength);
        builder.Property(connection => connection.RedirectChoice).HasConversion<string>().HasMaxLength(ConnectionColumns.EnumMaximumLength);
        builder.Property(connection => connection.ClientSecret).HasConversion(ConnectionColumns.ProtectedCredential);
        builder.Property(connection => connection.AccountKey).HasMaxLength(ConnectionColumns.AccountKeyMaximumLength);
        builder.Property(connection => connection.AccountName).HasMaxLength(ConnectionColumns.AccountNameMaximumLength);
        builder.Property(connection => connection.RefreshToken).HasConversion(ConnectionColumns.ProtectedCredential);
        builder.Property(connection => connection.GrantedScopes).HasConversion(ConnectionColumns.Scopes, ConnectionColumns.ScopesComparer);
        builder.Property(connection => connection.RequiredScopes).HasConversion(ConnectionColumns.Scopes, ConnectionColumns.ScopesComparer);
        builder.Property(connection => connection.State).HasConversion<string>().HasMaxLength(ConnectionColumns.EnumMaximumLength);
        builder.Property(connection => connection.Reason).HasConversion<string>().HasMaxLength(ConnectionColumns.EnumMaximumLength);
        builder.Property(connection => connection.ProviderCode).HasMaxLength(ConnectionColumns.ProviderCodeMaximumLength);
        builder.Property(connection => connection.TargetCalendarId).HasMaxLength(ConnectionCalendar.CalendarIdMaximumLength);
        builder.Property(connection => connection.TargetCalendarName).HasMaxLength(ConnectionCalendar.NameMaximumLength);
        builder.Property(connection => connection.Version).IsConcurrencyToken();
        builder.Ignore(connection => connection.Settings);

        // The label is unique ignoring case; one account is connected once per app registration.
        builder.HasIndex(connection => connection.NormalizedLabel).IsUnique();
        builder.HasIndex(connection => new { connection.Provider, connection.ClientId, connection.AccountKey }).IsUnique();

        builder.OwnsMany(connection => connection.Calendars, calendars =>
        {
            calendars.ToTable("ConnectionCalendars");
            calendars.WithOwner().HasForeignKey("ConnectionId");
            calendars.HasKey("ConnectionId", nameof(ConnectionCalendar.CalendarId));
            calendars.Property(calendar => calendar.CalendarId).HasMaxLength(ConnectionCalendar.CalendarIdMaximumLength);
            calendars.Property(calendar => calendar.Name).HasMaxLength(ConnectionCalendar.NameMaximumLength);
        });
        builder.Navigation(connection => connection.Calendars).HasField("_calendars");

        builder.HasMany<PendingAuthorization>()
            .WithOne()
            .HasForeignKey(pending => pending.ConnectionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
