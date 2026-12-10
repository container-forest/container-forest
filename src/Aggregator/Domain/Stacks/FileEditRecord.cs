using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Deployments;

namespace ContainerForest.Aggregator.Domain.Stacks;

/// <summary>A file a file edit commit changed, created or deleted, and what it holds afterwards.</summary>
/// <param name="Path">From the repository root.</param>
/// <param name="BlobSha">The git blob id of the new content; null when the commit deletes the file.</param>
public sealed record EditedFile(string Path, string? BlobSha);

/// <summary>
/// A commit the aggregator made for a person who edited plain files of a stack in the panel (ADR-0028): changes, new
/// files and deletions in the stack directory. The commit is endorsed when its parent is, it changes exactly the
/// recorded files to exactly the recorded blobs, and the editor may still deploy the stack.
/// </summary>
public sealed class FileEditRecord : Entity<FileEditRecordId>, IAggregatorCommitRecord
{
    public const int MaxNameLength = 128;

    public const int MaxFiles = 50;

    private List<EditedFile> files = [];

    private FileEditRecord(
        FileEditRecordId id, StackId stackId, CommitSha commit, CommitSha parent, UserId editedBy, string editedByName, DateTimeOffset createdAt)
        : base(id)
    {
        StackId = stackId;
        Commit = commit;
        Parent = parent;
        EditedBy = editedBy;
        EditedByName = editedByName;
        CreatedAt = createdAt;
    }

    // For EF Core.
    private FileEditRecord()
    {
        Commit = null!;
        Parent = null!;
        EditedByName = null!;
    }

    public StackId StackId { get; private init; }

    public CommitSha Commit { get; private init; }

    public CommitSha Parent { get; private init; }

    /// <summary>Every file the commit changes, once each.</summary>
    public IReadOnlyList<EditedFile> Files => files;

    public UserId EditedBy { get; private init; }

    /// <summary>Their name at the time, so history reads correctly after the user is renamed or removed.</summary>
    public string EditedByName { get; private init; }

    public DateTimeOffset CreatedAt { get; private init; }

    /// <param name="id">Known before the commit is made, since its message names the record.</param>
    /// <exception cref="DomainValidationException">A commit that is its own parent, no files or too many, a path listed twice, or a blob id that is not one.</exception>
    public static FileEditRecord Create(
        FileEditRecordId id,
        StackId stackId,
        CommitSha commit,
        CommitSha parent,
        IReadOnlyList<EditedFile> files,
        UserId editedBy,
        string editedByName,
        DateTimeOffset now)
    {
        if (commit == parent)
        {
            throw new DomainValidationException("A file edit commit cannot be its own parent.");
        }

        if (files.Count is 0 or > MaxFiles)
        {
            throw new DomainValidationException($"A file edit commit changes between 1 and {MaxFiles} files.");
        }

        if (files.Select(f => f.Path).Distinct(StringComparer.Ordinal).Count() != files.Count)
        {
            throw new DomainValidationException("Each edited file is listed once.");
        }

        foreach (var blob in files.Select(f => f.BlobSha).OfType<string>())
        {
            if (blob.Length != 40 || !blob.All(char.IsAsciiHexDigitLower))
            {
                throw new DomainValidationException($"'{blob}' is not a git blob id.");
            }
        }

        var name = editedByName.Length > MaxNameLength ? editedByName[..MaxNameLength] : editedByName;
        return new FileEditRecord(id, stackId, commit, parent, editedBy, name, now) { files = [.. files] };
    }
}
