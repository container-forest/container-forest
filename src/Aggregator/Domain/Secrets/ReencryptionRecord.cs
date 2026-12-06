using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Deployments;
using ContainerForest.Aggregator.Domain.Stacks;

namespace ContainerForest.Aggregator.Domain.Secrets;

/// <summary>A sops file a re-encryption commit changed, and the blob it wrote.</summary>
/// <param name="Path">From the repository root.</param>
/// <param name="NewDataKey">The file got a new data key because a recipient was removed (ADR-0024 point 6).</param>
public sealed record ReencryptedFile(string Path, string BlobSha, bool NewDataKey);

/// <summary>
/// A commit the aggregator made to bring a repository branch in line with the registered keys (ADR-0024 point 8): it
/// changes only the recipients of sops files and of <c>.sops.yaml</c>, so the plain text is the parent's. The commit is
/// endorsed when its parent is and it changes exactly the recorded blobs, each of which decrypts to what the parent had;
/// it adds no person to the endorsement. One commit serves every stack on the branch, so it belongs to the repository.
/// </summary>
public sealed class ReencryptionRecord : Entity<ReencryptionRecordId>, IAggregatorCommitRecord
{
    public const string SopsConfigPath = ".sops.yaml";

    public const int MaxFiles = 1000;

    public const int MaxReasonLength = 500;

    private List<ReencryptedFile> files = [];

    private ReencryptionRecord(
        ReencryptionRecordId id,
        RepositoryId repositoryId,
        BranchName branch,
        CommitSha commit,
        CommitSha parent,
        string? sopsConfigBlobSha,
        UserId requestedBy,
        string requestedByName,
        string reason,
        DateTimeOffset createdAt)
        : base(id)
    {
        RepositoryId = repositoryId;
        Branch = branch;
        Commit = commit;
        Parent = parent;
        SopsConfigBlobSha = sopsConfigBlobSha;
        RequestedBy = requestedBy;
        RequestedByName = requestedByName;
        Reason = reason;
        CreatedAt = createdAt;
    }

    // For EF Core.
    private ReencryptionRecord()
    {
        Branch = null!;
        Commit = null!;
        Parent = null!;
        RequestedByName = null!;
        Reason = null!;
    }

    public RepositoryId RepositoryId { get; private init; }

    public BranchName Branch { get; private init; }

    public CommitSha Commit { get; private init; }

    public CommitSha Parent { get; private init; }

    /// <summary>The files re-encrypted, with their new blobs.</summary>
    public IReadOnlyList<ReencryptedFile> Files => files;

    /// <summary>The new blob of <c>.sops.yaml</c>; null when the commit leaves it as it is.</summary>
    public string? SopsConfigBlobSha { get; private init; }

    /// <summary>Who asked for the re-encryption; shown, but it endorses nothing.</summary>
    public UserId RequestedBy { get; private init; }

    public string RequestedByName { get; private init; }

    /// <summary>What changed, by key name: "added recovery key offline-backup; removed …".</summary>
    public string Reason { get; private init; }

    public DateTimeOffset CreatedAt { get; private init; }

    /// <summary>Every path the commit changes.</summary>
    public IEnumerable<string> ChangedPaths =>
        SopsConfigBlobSha is null ? files.Select(f => f.Path) : files.Select(f => f.Path).Append(SopsConfigPath);

    /// <param name="id">Known before the commit is made, since its message names the record.</param>
    /// <exception cref="DomainValidationException">A commit that is its own parent, nothing changed, or a blob id that is not one.</exception>
    public static ReencryptionRecord Create(
        ReencryptionRecordId id,
        RepositoryId repositoryId,
        BranchName branch,
        CommitSha commit,
        CommitSha parent,
        IReadOnlyList<ReencryptedFile> files,
        string? sopsConfigBlobSha,
        UserId requestedBy,
        string requestedByName,
        string reason,
        DateTimeOffset now)
    {
        if (commit == parent)
        {
            throw new DomainValidationException("A re-encryption commit cannot be its own parent.");
        }

        if (files.Count == 0 && sopsConfigBlobSha is null)
        {
            throw new DomainValidationException("A re-encryption commit changes at least one file.");
        }

        if (files.Count > MaxFiles)
        {
            throw new DomainValidationException($"A re-encryption commit changes at most {MaxFiles} files.");
        }

        foreach (var blob in files.Select(f => f.BlobSha).Append(sopsConfigBlobSha).OfType<string>())
        {
            if (blob.Length != 40 || !blob.All(char.IsAsciiHexDigitLower))
            {
                throw new DomainValidationException($"'{blob}' is not a git blob id.");
            }
        }

        if (files.Any(f => f.Path == SopsConfigPath) || files.Select(f => f.Path).Distinct(StringComparer.Ordinal).Count() != files.Count)
        {
            throw new DomainValidationException("Each re-encrypted file is listed once, and .sops.yaml is not one of them.");
        }

        return new ReencryptionRecord(
            id, repositoryId, branch, commit, parent, sopsConfigBlobSha, requestedBy,
            requestedByName.Length > 128 ? requestedByName[..128] : requestedByName,
            reason.Length > MaxReasonLength ? reason[..MaxReasonLength] : reason,
            now)
        {
            files = [.. files],
        };
    }
}
