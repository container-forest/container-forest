using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Deployments;
using ContainerForest.Aggregator.Domain.Stacks;

namespace ContainerForest.Aggregator.Domain.Secrets;

/// <summary>
/// A commit the aggregator made for a person who edited one secret file in the panel (ADR-0020). The commit is endorsed
/// when its parent is, it changes nothing but <see cref="Path"/>, the new file is exactly <see cref="BlobSha"/>, and the
/// editor may still deploy the stack: the person endorses the file, the parent's endorsement the rest of the tree.
/// </summary>
public sealed class SecretEditRecord : Entity<SecretEditRecordId>, IAggregatorCommitRecord
{
    public const int MaxNameLength = 128;

    public const int MaxRecipients = 64;

    private List<string> recipientsBefore = [];
    private List<string> recipientsAfter = [];

    private SecretEditRecord(
        SecretEditRecordId id,
        StackId stackId,
        CommitSha commit,
        CommitSha parent,
        StackFilePath path,
        string blobSha,
        UserId editedBy,
        string editedByName,
        DateTimeOffset createdAt)
        : base(id)
    {
        StackId = stackId;
        Commit = commit;
        Parent = parent;
        Path = path;
        BlobSha = blobSha;
        EditedBy = editedBy;
        EditedByName = editedByName;
        CreatedAt = createdAt;
    }

    // For EF Core.
    private SecretEditRecord()
    {
        Commit = null!;
        Parent = null!;
        Path = null!;
        BlobSha = null!;
        EditedByName = null!;
    }

    public StackId StackId { get; private init; }

    public CommitSha Commit { get; private init; }

    public CommitSha Parent { get; private init; }

    /// <summary>The one file the commit changes, from the repository root.</summary>
    public StackFilePath Path { get; private init; }

    /// <summary>The git blob id of the new ciphertext: binds the record to the exact content the editor saved.</summary>
    public string BlobSha { get; private init; }

    public UserId EditedBy { get; private init; }

    /// <summary>Their name at the time, so history reads correctly after the user is renamed or removed.</summary>
    public string EditedByName { get; private init; }

    /// <summary>The age recipients of the file before the edit.</summary>
    public IReadOnlyList<string> RecipientsBefore => recipientsBefore;

    /// <summary>The age recipients of the file the edit committed.</summary>
    public IReadOnlyList<string> RecipientsAfter => recipientsAfter;

    public DateTimeOffset CreatedAt { get; private init; }

    /// <param name="id">Known before the commit is made, since its message names the record.</param>
    /// <exception cref="DomainValidationException">A commit that is its own parent, or a blob id that is not one.</exception>
    public static SecretEditRecord Create(
        SecretEditRecordId id,
        StackId stackId,
        CommitSha commit,
        CommitSha parent,
        StackFilePath path,
        string blobSha,
        UserId editedBy,
        string editedByName,
        IReadOnlyList<string> recipientsBefore,
        IReadOnlyList<string> recipientsAfter,
        DateTimeOffset now)
    {
        if (commit == parent)
        {
            throw new DomainValidationException("A secret edit commit cannot be its own parent.");
        }

        if (blobSha.Length != 40 || !blobSha.All(char.IsAsciiHexDigitLower))
        {
            throw new DomainValidationException($"'{blobSha}' is not a git blob id.");
        }

        var name = editedByName.Length > MaxNameLength ? editedByName[..MaxNameLength] : editedByName;
        return new SecretEditRecord(id, stackId, commit, parent, path, blobSha, editedBy, name, now)
        {
            recipientsBefore = [.. recipientsBefore.Take(MaxRecipients)],
            recipientsAfter = [.. recipientsAfter.Take(MaxRecipients)],
        };
    }
}
