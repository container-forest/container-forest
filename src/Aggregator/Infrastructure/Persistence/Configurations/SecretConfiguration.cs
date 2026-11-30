using System.Text.Json;
using ContainerForest.Aggregator.Domain.Secrets;
using ContainerForest.Aggregator.Domain.Stacks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace ContainerForest.Aggregator.Infrastructure.Persistence.Configurations;

internal sealed class SecretEditRecordConfiguration : IEntityTypeConfiguration<SecretEditRecord>
{
    private static readonly ValueConverter<List<string>, string> RecipientsConverter = new(
        recipients => JsonSerializer.Serialize(recipients, JsonSerializerOptions.Default),
        json => JsonSerializer.Deserialize<List<string>>(json, JsonSerializerOptions.Default) ?? new List<string>());

    private static readonly ValueComparer<List<string>> RecipientsComparer = new(
        (a, b) => a!.SequenceEqual(b!),
        list => list.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode(StringComparison.Ordinal))),
        list => list.ToList());

    public void Configure(EntityTypeBuilder<SecretEditRecord> builder)
    {
        builder.ToTable("SecretEditRecords");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();

        builder.Property(r => r.Commit)
            .HasConversion(sha => sha.Value, value => CommitSha.Parse(value))
            .HasMaxLength(64);
        builder.Property(r => r.Parent)
            .HasConversion(sha => sha.Value, value => CommitSha.Parse(value))
            .HasMaxLength(64);
        builder.HasIndex(r => new { r.StackId, r.Commit }).IsUnique();

        builder.Property(r => r.Path)
            .HasConversion(path => path.Value, value => StackFilePath.Parse(value))
            .HasMaxLength(StackFilePath.MaxLength);
        builder.Property(r => r.BlobSha).HasMaxLength(40);
        builder.Property(r => r.EditedByName).HasMaxLength(SecretEditRecord.MaxNameLength);

        builder.Property<List<string>>("recipientsBefore")
            .HasColumnName("RecipientsBefore")
            .HasConversion(RecipientsConverter, RecipientsComparer)
            .IsRequired();
        builder.Ignore(r => r.RecipientsBefore);
        builder.Property<List<string>>("recipientsAfter")
            .HasColumnName("RecipientsAfter")
            .HasConversion(RecipientsConverter, RecipientsComparer)
            .IsRequired();
        builder.Ignore(r => r.RecipientsAfter);

        // Records go with the stack: they only endorse its own commits. No foreign key to the user, whose name is kept
        // and whose permissions are checked again at every deployment.
        builder.HasOne<Stack>().WithMany().HasForeignKey(r => r.StackId).OnDelete(DeleteBehavior.Cascade);
    }
}
