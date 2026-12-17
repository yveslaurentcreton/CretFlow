using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CretFlow.Api.Attention;

internal sealed class AttentionItemConfiguration : IEntityTypeConfiguration<AttentionItem>
{
    private const int DetailsMaximumLength = 2000;

    private static readonly JsonSerializerOptions DetailsJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly ValueComparer<AttentionDetails> DetailsComparer = new(
        (left, right) => Serialize(left!) == Serialize(right!),
        details => Serialize(details).GetHashCode(StringComparison.Ordinal),
        details => Deserialize(Serialize(details)));

    public void Configure(EntityTypeBuilder<AttentionItem> builder)
    {
        builder.ToTable("AttentionItems");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.Version).IsConcurrencyToken();
        builder.Property(item => item.Kind).HasMaxLength(AttentionItem.KindMaximumLength);
        builder.Property(item => item.SubjectKind).HasMaxLength(AttentionSubject.KindMaximumLength);
        builder.Property(item => item.Details)
            .HasConversion(details => Serialize(details), value => Deserialize(value), DetailsComparer)
            .HasMaxLength(DetailsMaximumLength);
        builder.Ignore(item => item.Subject);
        builder.Ignore(item => item.IsOpen);

        // One open item per condition: raising it again finds this one, and a second writer that raced to add it fails.
        builder.HasIndex(item => new { item.Kind, item.SubjectKind, item.SubjectId })
            .IsUnique()
            .HasFilter("\"ResolvedAt\" IS NULL")
            .HasDatabaseName("IX_AttentionItems_Open");
        builder.HasIndex(item => new { item.SubjectKind, item.SubjectId });
        builder.HasIndex(item => item.ResolvedAt);
    }

    private static string Serialize(AttentionDetails details) => JsonSerializer.Serialize(details, DetailsJson);

    private static AttentionDetails Deserialize(string value) => JsonSerializer.Deserialize<AttentionDetails>(value, DetailsJson) ?? AttentionDetails.None;
}
