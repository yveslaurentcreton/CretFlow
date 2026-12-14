using CretFlow.Api.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CretFlow.Api.Runs;

internal sealed class LinkConfiguration : IEntityTypeConfiguration<Link>
{
    public const int SourceKeyMaximumLength = 1024;
    public const int TargetIdMaximumLength = 1024;
    public const int HashMaximumLength = 128;
    public const int ProviderValueMaximumLength = 1024;

    public void Configure(EntityTypeBuilder<Link> builder)
    {
        builder.ToTable("Links");
        builder.HasKey(link => link.Id);
        builder.Property(link => link.Id).ValueGeneratedNever();
        builder.Property(link => link.SourceKey).HasMaxLength(SourceKeyMaximumLength);
        builder.Property(link => link.TargetId).HasMaxLength(TargetIdMaximumLength);
        builder.Property(link => link.ContentHash).HasMaxLength(HashMaximumLength);
        builder.Property(link => link.Etag).HasMaxLength(ProviderValueMaximumLength);
        builder.Property(link => link.ChangeKey).HasMaxLength(ProviderValueMaximumLength);
        builder.Property(link => link.SeriesId).HasMaxLength(SourceKeyMaximumLength);
        builder.Property(link => link.State).HasConversion<string>().HasMaxLength(FlowConfiguration.EnumMaximumLength);
        builder.Property(link => link.Mark).HasConversion<string>().HasMaxLength(FlowConfiguration.EnumMaximumLength);

        builder.HasIndex(link => new { link.FlowId, link.SourceKey }).IsUnique();

        // The trigger's series rule asks for the active links of one series (S-045).
        builder.HasIndex(link => new { link.FlowId, link.SeriesId, link.State });

        // A flow's mirrors go with it (S-050 removes them on the target first, or keeps them).
        builder.HasOne<Flow>().WithMany().HasForeignKey(link => link.FlowId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RemovedMirrorConfiguration : IEntityTypeConfiguration<RemovedMirror>
{
    public void Configure(EntityTypeBuilder<RemovedMirror> builder)
    {
        builder.ToTable("RemovedMirrors");
        builder.HasKey(removed => new { removed.FlowId, removed.SourceKey });
        builder.Property(removed => removed.SourceKey).HasMaxLength(LinkConfiguration.SourceKeyMaximumLength);
        builder.HasOne<Flow>().WithMany().HasForeignKey(removed => removed.FlowId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RetryItemConfiguration : IEntityTypeConfiguration<RetryItem>
{
    public void Configure(EntityTypeBuilder<RetryItem> builder)
    {
        builder.ToTable("RetryItems");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.SourceKey).HasMaxLength(LinkConfiguration.SourceKeyMaximumLength);
        builder.Property(item => item.Operation).HasConversion<string>().HasMaxLength(FlowConfiguration.EnumMaximumLength);
        builder.Property(item => item.LastErrorCode).HasMaxLength(RunItem.ErrorCodeMaximumLength);
        builder.HasIndex(item => new { item.FlowId, item.SourceKey }).IsUnique();

        // The retry step asks for the flow's items that are due (S-026).
        builder.HasIndex(item => new { item.FlowId, item.NextAttemptAt });
        builder.HasOne<Flow>().WithMany().HasForeignKey(item => item.FlowId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RunConfiguration : IEntityTypeConfiguration<Run>
{
    public void Configure(EntityTypeBuilder<Run> builder)
    {
        builder.ToTable("Runs");
        builder.HasKey(run => run.Id);
        builder.Property(run => run.Id).ValueGeneratedNever();
        builder.Property(run => run.FlowName).HasMaxLength(Flow.NameMaximumLength);
        builder.Property(run => run.Reason).HasConversion<string>().HasMaxLength(FlowConfiguration.EnumMaximumLength);
        builder.Property(run => run.Note).HasMaxLength(Run.NoteMaximumLength);
        builder.Property(run => run.Outcome).HasConversion<string>().HasMaxLength(FlowConfiguration.EnumMaximumLength);
        builder.Property(run => run.Duration).HasConversion<long?>();
        RunCountsColumns.Map(builder.ComplexProperty(run => run.Counts));

        // No foreign key to the flow: runs outlive a deleted flow until their retention. The history lists by flow and
        // time, and the retention removes by time (S-028).
        builder.HasIndex(run => new { run.FlowId, run.StartedAt });
        builder.HasIndex(run => run.StartedAt);
        builder.HasMany<RunNode>().WithOne().HasForeignKey(node => node.RunId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany<RunItem>().WithOne().HasForeignKey(item => item.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RunNodeConfiguration : IEntityTypeConfiguration<RunNode>
{
    public void Configure(EntityTypeBuilder<RunNode> builder)
    {
        builder.ToTable("RunNodes");
        builder.HasKey(node => new { node.RunId, node.NodeId });
        builder.Property(node => node.NodeId).HasMaxLength(RunNode.NodeIdMaximumLength);
        builder.Property(node => node.Outcome).HasConversion<string>().HasMaxLength(FlowConfiguration.EnumMaximumLength);
        builder.Property(node => node.Duration).HasConversion<long>();
        RunCountsColumns.Map(builder.ComplexProperty(node => node.Counts));
    }
}

internal sealed class RunItemConfiguration : IEntityTypeConfiguration<RunItem>
{
    public const int SourceKeyHashLength = 64;

    public void Configure(EntityTypeBuilder<RunItem> builder)
    {
        builder.ToTable("RunItems");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.Action).HasConversion<string>().HasMaxLength(FlowConfiguration.EnumMaximumLength);
        builder.Property(item => item.NodeId).HasMaxLength(RunNode.NodeIdMaximumLength);
        builder.Property(item => item.SourceKeyHash).HasMaxLength(SourceKeyHashLength);
        builder.Property(item => item.ErrorCode).HasMaxLength(RunItem.ErrorCodeMaximumLength);
        builder.Property(item => item.Note).HasMaxLength(Run.NoteMaximumLength);
        builder.HasIndex(item => new { item.RunId, item.Position });

        // The history of one appointment lists its link's items across runs (REQ-080, S-028).
        builder.HasIndex(item => item.LinkId);
        builder.HasMany(item => item.Fields).WithOne().HasForeignKey(field => field.RunItemId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RunItemFieldConfiguration : IEntityTypeConfiguration<RunItemField>
{
    public void Configure(EntityTypeBuilder<RunItemField> builder)
    {
        builder.ToTable("RunItemFields");
        builder.HasKey(field => new { field.RunItemId, field.Field });
        builder.Property(field => field.Field).HasConversion<string>().HasMaxLength(FlowConfiguration.EnumMaximumLength);
    }
}

internal static class RunCountsColumns
{
    public static void Map(ComplexPropertyBuilder<RunCounts> counts)
    {
        counts.Property(count => count.Read).HasColumnName(nameof(RunCounts.Read));
        counts.Property(count => count.Created).HasColumnName(nameof(RunCounts.Created));
        counts.Property(count => count.Updated).HasColumnName(nameof(RunCounts.Updated));
        counts.Property(count => count.Removed).HasColumnName(nameof(RunCounts.Removed));
        counts.Property(count => count.Retired).HasColumnName(nameof(RunCounts.Retired));
        counts.Property(count => count.Recreated).HasColumnName(nameof(RunCounts.Recreated));
        counts.Property(count => count.Skipped).HasColumnName(nameof(RunCounts.Skipped));
        counts.Property(count => count.Failed).HasColumnName(nameof(RunCounts.Failed));
    }
}
