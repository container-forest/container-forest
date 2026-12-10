namespace ContainerForest.Agent.Stacks;

/// <param name="Directory">The stack directory, which compose runs in; its path never changes between deployments.</param>
/// <param name="FilesChanged">
/// A file other than the compose file is new, changed or gone since the previous deployment. False for the first one:
/// compose then creates every container, which reads the files anyway.
/// </param>
public sealed record StackWriteResult(string Directory, bool FilesChanged);

/// <summary>Stack files on the host: the stack directory and the stack's secret files on tmpfs.</summary>
public interface IStackFileStore
{
    /// <summary>Whether the stack has been deployed on this host, i.e. its directory exists.</summary>
    bool Exists(string stackName);

    /// <summary>
    /// Replaces the stack's files with <paramref name="layout"/>, leaving files the containers created alone.
    /// A bundle that conflicts with the host is rejected before anything changes; after that every file is replaced
    /// atomically. The previous version is kept for a rollback.
    /// </summary>
    /// <exception cref="Commands.StackFileConflictException">A path is a directory or goes through a symbolic link on the host.</exception>
    Task<StackWriteResult> WriteAsync(StackLayout layout, CancellationToken cancellationToken);

    /// <summary>Removes the previous version of the stack's secrets once compose runs with the new ones.</summary>
    void DiscardPreviousSecrets(string stackName);

    /// <summary>Removes all secret files of the stack, e.g. after its containers are removed.</summary>
    void DeleteSecrets(string stackName);

    /// <summary>
    /// Git's blob ids of the files the last deployment wrote into the stack directory, except secrets; nothing is
    /// changed. Null when the stack has no manifest.
    /// </summary>
    /// <param name="maxBytes">Files larger than this are reported as too large, not read.</param>
    Task<IReadOnlyList<HashedStackFile>?> HashAsync(string stackName, long maxBytes, CancellationToken cancellationToken);
}

/// <summary>A deployed file as it is on the host now.</summary>
/// <param name="Path">Relative to the stack directory, as in the manifest.</param>
/// <param name="BlobSha">Git's blob id of the content; null unless <paramref name="State"/> is <see cref="HashedFileState.Present"/>.</param>
public sealed record HashedStackFile(string Path, HashedFileState State, string? BlobSha);

public enum HashedFileState
{
    Present,
    Missing,
    NotAFile,
    TooLarge,
}
