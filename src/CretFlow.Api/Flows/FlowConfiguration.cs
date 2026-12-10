using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CretFlow.Api.Flows;

internal sealed class FlowConfiguration : IEntityTypeConfiguration<Flow>
{
    public const int EnumMaximumLength = 40;
    public const int MarkerEventIdMaximumLength = 1024;

    public void Configure(EntityTypeBuilder<Flow> builder)
    {
        builder.ToTable("Flows");
        builder.HasKey(flow => flow.Id);
        builder.Property(flow => flow.Id).ValueGeneratedNever();
        builder.Property(flow => flow.Version).IsConcurrencyToken();
        builder.Property(flow => flow.Name).HasMaxLength(Flow.NameMaximumLength);
        builder.Property(flow => flow.State).HasConversion<string>().HasMaxLength(EnumMaximumLength);
        builder.Property(flow => flow.PauseReason).HasConversion<string>().HasMaxLength(EnumMaximumLength);
        builder.Property(flow => flow.DeletionChoice).HasConversion<string>().HasMaxLength(EnumMaximumLength);
        builder.Property(flow => flow.MarkerEventId).HasMaxLength(MarkerEventIdMaximumLength);
        builder.Ignore(flow => flow.Definition);

        // The scheduler looks for flows whose due time has passed.
        builder.HasIndex(flow => flow.NextDueAt);

        builder.HasMany<FlowVersion>()
            .WithOne()
            .HasForeignKey(version => version.FlowId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class FlowVersionConfiguration : IEntityTypeConfiguration<FlowVersion>
{
    public void Configure(EntityTypeBuilder<FlowVersion> builder)
    {
        builder.ToTable("FlowVersions");
        builder.HasKey(version => new { version.FlowId, version.Version });
    }
}

internal sealed class FlowDefaultsConfiguration : IEntityTypeConfiguration<FlowDefaults>
{
    public void Configure(EntityTypeBuilder<FlowDefaults> builder)
    {
        builder.ToTable("FlowDefaults");
        builder.HasKey(defaults => defaults.Id);
        builder.Property(defaults => defaults.Id).ValueGeneratedNever();
        builder.Property(defaults => defaults.DetailLevel).HasConversion<string>().HasMaxLength(FlowConfiguration.EnumMaximumLength);
        builder.Property(defaults => defaults.PrivateAppointments).HasConversion<string>().HasMaxLength(FlowConfiguration.EnumMaximumLength);
        builder.Property(defaults => defaults.Reminders).HasConversion<string>().HasMaxLength(FlowConfiguration.EnumMaximumLength);
        builder.Property(defaults => defaults.UnansweredMark).HasMaxLength(Shape.CalendarShapeNodeType.MarkMaximumLength);
        builder.Property(defaults => defaults.TentativeMark).HasMaxLength(Shape.CalendarShapeNodeType.MarkMaximumLength);
        builder.Property(defaults => defaults.DeclinedMark).HasMaxLength(Shape.CalendarShapeNodeType.MarkMaximumLength);
        builder.HasData(FlowDefaults.Initial());
    }
}
