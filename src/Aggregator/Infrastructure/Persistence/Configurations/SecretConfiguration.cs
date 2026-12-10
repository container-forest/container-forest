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

internal sealed class RecoveryKeyConfiguration : IEntityTypeConfiguration<RecoveryKey>
{
    public void Configure(EntityTypeBuilder<RecoveryKey> builder)
    {
        builder.ToTable("RecoveryKeys");
        builder.HasKey(k => k.Id);
        builder.Property(k => k.Id).ValueGeneratedNever();
        builder.Property(k => k.Name).HasMaxLength(RecoveryKey.MaxNameLength);
        builder.Property(k => k.Recipient).HasMaxLength(62);
        builder.Property(k => k.Description).HasMaxLength(RecoveryKey.MaxDescriptionLength);
        builder.Property(k => k.CreatedByName).HasMaxLength(128);
        builder.Property(k => k.RemovedByName).HasMaxLength(128);
        builder.Ignore(k => k.IsRemoved);

        // Unique among keys in use; removed ones stay so they can be named, and a name or key may be registered again.
        builder.HasIndex(k => k.Name).IsUnique().HasFilter("\"RemovedAt\" IS NULL");
        builder.HasIndex(k => k.Recipient).IsUnique().HasFilter("\"RemovedAt\" IS NULL");

        // A key of an environment goes with it: it may read nothing else.
        builder.HasOne<Domain.Environments.DockerEnvironment>().WithMany().HasForeignKey(k => k.EnvironmentId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ReencryptionRecordConfiguration : IEntityTypeConfiguration<ReencryptionRecord>
{
    private static readonly ValueConverter<List<ReencryptedFile>, string> FilesConverter = new(
        files => JsonSerializer.Serialize(files, JsonSerializerOptions.Default),
        json => JsonSerializer.Deserialize<List<ReencryptedFile>>(json, JsonSerializerOptions.Default) ?? new List<ReencryptedFile>());

    private static readonly ValueComparer<List<ReencryptedFile>> FilesComparer = new(
        (a, b) => a!.SequenceEqual(b!),
        list => list.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode())),
        list => list.ToList());

    public void Configure(EntityTypeBuilder<ReencryptionRecord> builder)
    {
        builder.ToTable("ReencryptionRecords");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();

        builder.Property(r => r.Branch)
            .HasConversion(branch => branch.Value, value => BranchName.Parse(value))
            .HasMaxLength(255);
        builder.Property(r => r.Commit)
            .HasConversion(sha => sha.Value, value => CommitSha.Parse(value))
            .HasMaxLength(64);
        builder.Property(r => r.Parent)
            .HasConversion(sha => sha.Value, value => CommitSha.Parse(value))
            .HasMaxLength(64);
        builder.HasIndex(r => new { r.RepositoryId, r.Commit }).IsUnique();

        builder.Property(r => r.SopsConfigBlobSha).HasMaxLength(40);
        builder.Property(r => r.RequestedByName).HasMaxLength(128);
        builder.Property(r => r.Reason).HasMaxLength(ReencryptionRecord.MaxReasonLength);
        builder.Property<List<ReencryptedFile>>("files")
            .HasColumnName("Files")
            .HasConversion(FilesConverter, FilesComparer)
            .IsRequired();
        builder.Ignore(r => r.Files);
        builder.Ignore(r => r.ChangedPaths);

        // Records go with the repository: they only endorse its own commits.
        builder.HasOne<Domain.Repositories.GitRepository>().WithMany().HasForeignKey(r => r.RepositoryId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class FileEditRecordConfiguration : IEntityTypeConfiguration<FileEditRecord>
{
    private static readonly ValueConverter<List<EditedFile>, string> FilesConverter = new(
        files => JsonSerializer.Serialize(files, JsonSerializerOptions.Default),
        json => JsonSerializer.Deserialize<List<EditedFile>>(json, JsonSerializerOptions.Default) ?? new List<EditedFile>());

    private static readonly ValueComparer<List<EditedFile>> FilesComparer = new(
        (a, b) => a!.SequenceEqual(b!),
        list => list.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode())),
        list => list.ToList());

    public void Configure(EntityTypeBuilder<FileEditRecord> builder)
    {
        builder.ToTable("FileEditRecords");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();

        builder.Property(r => r.Commit)
            .HasConversion(sha => sha.Value, value => CommitSha.Parse(value))
            .HasMaxLength(64);
        builder.Property(r => r.Parent)
            .HasConversion(sha => sha.Value, value => CommitSha.Parse(value))
            .HasMaxLength(64);
        builder.HasIndex(r => new { r.StackId, r.Commit }).IsUnique();

        builder.Property(r => r.EditedByName).HasMaxLength(FileEditRecord.MaxNameLength);
        builder.Property<List<EditedFile>>("files")
            .HasColumnName("Files")
            .HasConversion(FilesConverter, FilesComparer)
            .IsRequired();
        builder.Ignore(r => r.Files);

        // Records go with the stack, as secret edits do; the editor's permissions are checked again at every deployment.
        builder.HasOne<Stack>().WithMany().HasForeignKey(r => r.StackId).OnDelete(DeleteBehavior.Cascade);
    }
}
