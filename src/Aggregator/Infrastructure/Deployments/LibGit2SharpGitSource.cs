using System.Collections.Concurrent;
using System.Text;
using ContainerForest.Aggregator.Application.Deployments;
using ContainerForest.Aggregator.Application.Images;
using ContainerForest.Aggregator.Application.Secrets;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Stacks;
using LibGit2Sharp;
using ContainerForest.Aggregator.Domain.Repositories;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using GitRepository = ContainerForest.Aggregator.Domain.Repositories.GitRepository;

namespace ContainerForest.Aggregator.Infrastructure.Deployments;

/// <summary>Configuration section "Git" (env: CF_GIT__...).</summary>
public sealed class GitOptions
{
    public const string SectionName = "Git";

    /// <summary>Where bare clones of stack repositories are kept between deployments; relative to the working directory.</summary>
    public string CacheDirectory { get; set; } = "git-cache";

    /// <summary>
    /// Largest bare clone of one repository. A larger one is deleted and the deployment fails: editors can add public
    /// repositories, and the aggregator's disk holds its database too.
    /// </summary>
    public long MaxCacheBytes { get; set; } = 1024L * 1024 * 1024;

    /// <summary>
    /// Lets public repositories (without a connection) be fetched from private, loopback and link-local addresses.
    /// Off by default: anyone with the Editor role can add such a repository (ADR-0006).
    /// </summary>
    public bool AllowPrivateHosts { get; set; }

    internal bool IsValid() => MaxCacheBytes > 0 && !string.IsNullOrWhiteSpace(CacheDirectory);
}

/// <summary>
/// Keeps a bare clone of each repository and fetches only the stack's branch into it. Files are read from
/// the commit's tree directly: there is no working copy, so nothing from the repository is ever checked out on disk.
/// </summary>
internal sealed partial class LibGit2SharpGitSource(
    IOptions<GitOptions> options, GitHostGuard hostGuard, ILogger<LibGit2SharpGitSource> logger) : IGitSource, ICommitInspector, IGitWriter
{
    private const string RemoteName = "origin";

    /// <summary>Commits a file's history looks through.</summary>
    private const int MaxHistoryWalk = 5000;

    // Entries of a whole tree read for re-encryption (ADR-0024); a deployment repository has far fewer.
    private const int MaxTreeWalk = 50_000;

    /// <summary>Where an aggregator's commit waits for its push: libgit2 pushes references, not bare commits.</summary>
    private const string PushRef = "refs/forest/image-update";

    // LibGit2Sharp must not write to one repository from two threads.
    private readonly ConcurrentDictionary<string, SemaphoreSlim> locks = new();

    public async Task<CommitSha> FetchAsync(
        GitRepository repository, GitAccess access, BranchName branch, CancellationToken cancellationToken)
    {
        if (!access.IsTrustedHost && !options.Value.AllowPrivateHosts)
        {
            await hostGuard.EnsurePublicAsync(repository.Url, cancellationToken);
        }

        return await FetchAsync(
            repository.Id.ToString(), repository.Url.ToString(), access.Credentials, branch, cancellationToken, detailedErrors: access.IsTrustedHost);
    }

    public Task<GitSnapshot> ReadAsync(
        GitRepository repository, CommitSha commit, string directory, long maxBytes, CancellationToken cancellationToken) =>
        ReadAsync(repository.Id.ToString(), commit, directory, maxBytes, cancellationToken);

    public Task<CommitSignatureData?> ReadSignatureAsync(
        GitRepository repository, CommitSha commit, CancellationToken cancellationToken) =>
        ReadSignatureAsync(repository.Id.ToString(), commit, cancellationToken);

    public Task<bool> DescendsFromAsync(
        GitRepository repository, CommitSha commit, CommitSha ancestor, CancellationToken cancellationToken) =>
        DescendsFromAsync(repository.Id.ToString(), commit, ancestor, cancellationToken);

    public Task<CommitDiff?> DiffAsync(GitRepository repository, CommitSha commit, string path, CancellationToken cancellationToken) =>
        DiffAsync(repository.Id.ToString(), commit, path, cancellationToken);

    public Task<CommitSha> CreateCommitAsync(
        GitRepository repository, GitFileCommit commit, Func<byte[], Task<string>> sign, CancellationToken cancellationToken) =>
        CreateCommitAsync(repository.Id.ToString(), commit, sign, cancellationToken);

    public Task<byte[]?> ReadFileAsync(
        GitRepository repository, CommitSha commit, string path, long maxBytes, CancellationToken cancellationToken) =>
        ReadFileAsync(repository.Id.ToString(), commit, path, maxBytes, cancellationToken);

    public Task<IReadOnlyList<FileCommit>> HistoryAsync(
        GitRepository repository, CommitSha head, string path, int limit, CancellationToken cancellationToken) =>
        HistoryAsync(repository.Id.ToString(), head, path, limit, cancellationToken);

    /// <param name="cacheKey">Name of the bare clone's directory, as for <see cref="FetchAsync(string, string, GitCredentials?, BranchName, CancellationToken, bool)"/>.</param>
    internal Task<byte[]?> ReadFileAsync(string cacheKey, CommitSha sha, string path, long maxBytes, CancellationToken cancellationToken) =>
        WithLockAsync(cacheKey, () =>
        {
            using var repository = OpenFetched(cacheKey, sha, out var commit);
            if (commit.Tree[path] is not { TargetType: TreeEntryTargetType.Blob } entry || entry.Mode == Mode.SymbolicLink)
            {
                return null;
            }

            var blob = (Blob)entry.Target;
            if (blob.Size > maxBytes)
            {
                throw new DeploymentFailedException($"'{path}' is larger than {maxBytes / 1024} KiB.");
            }

            return Content(entry);
        }, cancellationToken);

    /// <param name="cacheKey">Name of the bare clone's directory, as for <see cref="FetchAsync(string, string, GitCredentials?, BranchName, CancellationToken, bool)"/>.</param>
    internal Task<IReadOnlyList<FileCommit>> HistoryAsync(string cacheKey, CommitSha head, string path, int limit, CancellationToken cancellationToken) =>
        WithLockAsync(cacheKey, () =>
        {
            using var repository = OpenFetched(cacheKey, head, out var commit);

            // A commit changed the file when its blob differs from the first parent's. Renames are not followed, and
            // the walk stops after MaxHistoryWalk commits: an old secret is found through the panel's commit picker.
            var walk = repository.Commits.QueryBy(new CommitFilter
            {
                IncludeReachableFrom = commit,
                SortBy = CommitSortStrategies.Topological | CommitSortStrategies.Time,
                FirstParentOnly = true,
            });
            return (IReadOnlyList<FileCommit>)walk
                .Take(MaxHistoryWalk)
                .Where(c => c[path]?.Target.Id != c.Parents.FirstOrDefault()?[path]?.Target.Id)
                .Take(limit)
                .Select(c => new FileCommit(CommitSha.Parse(c.Sha), c.Author.Name, c.Author.When, c.MessageShort))
                .ToList();
        }, cancellationToken);

    public Task<IReadOnlyList<RepositoryFile>> ReadFilesAsync(
        GitRepository repository, CommitSha commit, long maxBytesPerFile, CancellationToken cancellationToken) =>
        ReadFilesAsync(repository.Id.ToString(), commit, maxBytesPerFile, cancellationToken);

    public Task<IReadOnlyList<ChangedPath>> ChangedPathsAsync(
        GitRepository repository, CommitSha from, CommitSha to, CancellationToken cancellationToken) =>
        ChangedPathsAsync(repository.Id.ToString(), from, to, cancellationToken);

    public Task<IReadOnlyList<string>?> MessagesSinceAsync(
        GitRepository repository, CommitSha head, CommitSha since, int limit, CancellationToken cancellationToken) =>
        MessagesSinceAsync(repository.Id.ToString(), head, since, limit, cancellationToken);

    /// <param name="cacheKey">Name of the bare clone's directory, as for <see cref="FetchAsync(string, string, GitCredentials?, BranchName, CancellationToken, bool)"/>.</param>
    internal Task<IReadOnlyList<RepositoryFile>> ReadFilesAsync(
        string cacheKey, CommitSha commit, long maxBytesPerFile, CancellationToken cancellationToken) =>
        WithLockAsync(cacheKey, () =>
        {
            using var clone = OpenFetched(cacheKey, commit, out var found);
            var files = new List<RepositoryFile>();
            var walked = 0;
            void Walk(Tree tree, string prefix)
            {
                foreach (var entry in tree)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (++walked > MaxTreeWalk)
                    {
                        throw new DeploymentFailedException($"The repository has more than {MaxTreeWalk} files and directories.");
                    }

                    var path = prefix + entry.Name;
                    if (entry.TargetType == TreeEntryTargetType.Tree)
                    {
                        Walk((Tree)entry.Target, path + "/");
                    }
                    else if (entry.TargetType == TreeEntryTargetType.Blob && entry.Mode != Mode.SymbolicLink
                        && ((Blob)entry.Target).Size <= maxBytesPerFile)
                    {
                        files.Add(new RepositoryFile(path, Content(entry)!));
                    }
                }
            }

            Walk(found.Tree, "");
            return (IReadOnlyList<RepositoryFile>)files;
        }, cancellationToken);

    internal Task<IReadOnlyList<ChangedPath>> ChangedPathsAsync(
        string cacheKey, CommitSha from, CommitSha to, CancellationToken cancellationToken) =>
        WithLockAsync(cacheKey, () =>
        {
            using var clone = OpenFetched(cacheKey, to, out var target);
            var source = clone.Lookup<Commit>(from.Value) ?? throw new DeploymentFailedException($"Commit {from.Short} has not been fetched.");
            var changes = clone.Diff.Compare<TreeChanges>(source.Tree, target.Tree);
            return (IReadOnlyList<ChangedPath>)changes
                .SelectMany(c => c.Path == c.OldPath
                    ? new[] { new ChangedPath(c.Path, c.Status == ChangeKind.Modified ? c.OldMode != c.Mode : true) }
                    : new[] { new ChangedPath(c.OldPath, true), new ChangedPath(c.Path, true) })
                .Select(p => p with { Path = p.Path.Replace('\\', '/') })
                .DistinctBy(p => p.Path, StringComparer.Ordinal)
                .ToList();
        }, cancellationToken);

    internal Task<IReadOnlyList<string>?> MessagesSinceAsync(
        string cacheKey, CommitSha head, CommitSha since, int limit, CancellationToken cancellationToken) =>
        WithLockAsync(cacheKey, () =>
        {
            using var clone = OpenFetched(cacheKey, head, out var commit);
            if (clone.Lookup<Commit>(since.Value) is not { } ancestor)
            {
                return null;
            }

            var walk = clone.Commits.QueryBy(new CommitFilter { IncludeReachableFrom = commit, ExcludeReachableFrom = ancestor });
            var messages = walk.Take(limit + 1).Select(c => c.Message).ToList();
            return messages.Count > limit ? null : (IReadOnlyList<string>?)messages;
        }, cancellationToken);

    public Task<IReadOnlyList<FileCommit>?> CommitsSinceAsync(
        GitRepository repository, CommitSha head, CommitSha since, int limit, CancellationToken cancellationToken) =>
        CommitsSinceAsync(repository.Id.ToString(), head, since, limit, cancellationToken);

    internal Task<IReadOnlyList<FileCommit>?> CommitsSinceAsync(
        string cacheKey, CommitSha head, CommitSha since, int limit, CancellationToken cancellationToken) =>
        WithLockAsync(cacheKey, () =>
        {
            using var clone = OpenFetched(cacheKey, head, out var commit);
            if (clone.Lookup<Commit>(since.Value) is not { } ancestor)
            {
                return null;
            }

            var walk = clone.Commits.QueryBy(new CommitFilter
            {
                IncludeReachableFrom = commit, ExcludeReachableFrom = ancestor, SortBy = CommitSortStrategies.Topological | CommitSortStrategies.Time,
            });
            return (IReadOnlyList<FileCommit>?)walk.Take(limit)
                .Select(c => new FileCommit(CommitSha.Parse(c.Sha), c.Author.Name, c.Author.When, c.MessageShort))
                .ToList();
        }, cancellationToken);

    public Task PushAsync(GitRepository repository, GitAccess access, CommitSha commit, BranchName branch, CancellationToken cancellationToken) =>
        PushAsync(repository.Id.ToString(), access.Credentials, commit, branch, cancellationToken);

    /// <param name="cacheKey">Name of the bare clone's directory, as for <see cref="FetchAsync(string, string, GitCredentials?, BranchName, CancellationToken, bool)"/>.</param>
    internal Task<CommitDiff?> DiffAsync(string cacheKey, CommitSha sha, string path, CancellationToken cancellationToken) =>
        WithLockAsync(cacheKey, () =>
        {
            if (!Repository.IsValid(CachePath(cacheKey)))
            {
                return null;
            }

            using var repository = new Repository(CachePath(cacheKey));
            if (repository.Lookup<Commit>(sha.Value) is not { } commit || commit.Parents.Count() != 1)
            {
                return (CommitDiff?)null;
            }

            var parent = commit.Parents.Single();
            var changes = repository.Diff.Compare<TreeChanges>(parent.Tree, commit.Tree);
            var paths = changes.SelectMany(c => new[] { c.Path, c.OldPath })
                .Select(p => p.Replace('\\', '/'))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var before = parent.Tree[path];
            var after = commit.Tree[path];
            return new CommitDiff(
                CommitSha.Parse(parent.Sha),
                paths,
                Content(before),
                Content(after),
                ModeChanged: before is not null && after is not null && before.Mode != after.Mode,
                AfterExists: after is not null,
                AfterIsRegular: after is { Mode: Mode.NonExecutableFile, TargetType: TreeEntryTargetType.Blob });
        }, cancellationToken);

    private static byte[]? Content(TreeEntry? entry)
    {
        if (entry?.Target is not Blob blob || entry.Mode == Mode.SymbolicLink)
        {
            return null;
        }

        using var stream = blob.GetContentStream();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    /// <summary>
    /// Creates a commit that replaces files of its parent, signed: the commit object is built first, signed outside
    /// the lock (ssh-keygen may take a moment), and written with its signature. Nothing is pushed or checked out.
    /// </summary>
    internal async Task<CommitSha> CreateCommitAsync(
        string cacheKey, GitFileCommit file, Func<byte[], Task<string>> sign, CancellationToken cancellationToken)
    {
        var buffer = await WithLockAsync(cacheKey, () =>
        {
            using var repository = OpenFetched(cacheKey, file.Parent, out var parent);
            var definition = TreeDefinition.From(parent.Tree);
            foreach (var change in file.Changes)
            {
                var existing = parent.Tree[change.Path];
                var isFile = existing is { TargetType: TreeEntryTargetType.Blob } && existing.Mode != Mode.SymbolicLink;
                if (change.Content is null)
                {
                    if (!isFile)
                    {
                        throw new DeploymentFailedException($"'{change.Path}' is not a file at commit {file.Parent.Short}.");
                    }

                    definition.Remove(change.Path);
                    continue;
                }

                if (existing is null && change.MayCreate)
                {
                    // A new file must not be under a file or a link: git would refuse such a tree on checkout.
                    var parts = change.Path.Split('/');
                    for (var depth = 1; depth < parts.Length; depth++)
                    {
                        if (parent.Tree[string.Join('/', parts[..depth])] is { TargetType: not TreeEntryTargetType.Tree })
                        {
                            throw new DeploymentFailedException($"'{change.Path}' cannot be created: '{string.Join('/', parts[..depth])}' is a file.");
                        }
                    }

                    definition.Add(change.Path, repository.ObjectDatabase.CreateBlob(new MemoryStream(change.Content)), Mode.NonExecutableFile);
                    continue;
                }

                if (!isFile)
                {
                    throw new DeploymentFailedException($"'{change.Path}' is not a file at commit {file.Parent.Short}.");
                }

                var blob = repository.ObjectDatabase.CreateBlob(new MemoryStream(change.Content));
                definition.Add(change.Path, blob, existing!.Mode);
            }

            var tree = repository.ObjectDatabase.CreateTree(definition);
            var author = new Signature(file.AuthorName, file.AuthorEmail, file.When);
            var committer = file.CommitterName is { } name
                ? new Signature(name, file.CommitterEmail ?? file.AuthorEmail, file.When)
                : author;
            return Commit.CreateBuffer(author, committer, file.Message, tree, [parent], prettifyMessage: false, commentChar: null);
        }, cancellationToken);

        var signature = await sign(Encoding.UTF8.GetBytes(buffer));
        return await WithLockAsync(cacheKey, () =>
        {
            using var repository = new Repository(CachePath(cacheKey));
            var id = repository.ObjectDatabase.CreateCommitWithSignature(buffer, signature);
            return CommitSha.Parse(id.Sha);
        }, cancellationToken);
    }

    /// <summary>
    /// Pushes the commit to the branch without force, so a branch that moved on refuses it, and moves the clone's
    /// tracking branch to it: the deployment then finds it as fetched.
    /// </summary>
    internal Task PushAsync(string cacheKey, GitCredentials? credentials, CommitSha sha, BranchName branch, CancellationToken cancellationToken) =>
        WithLockAsync(cacheKey, () =>
        {
            using var repository = OpenFetched(cacheKey, sha, out var commit);
            var remote = repository.Network.Remotes[RemoteName]
                ?? throw new DeploymentFailedException("The repository has not been fetched yet.");
            string? refused = null;
            repository.Refs.Add(PushRef, commit.Id, allowOverwrite: true);
            try
            {
                repository.Network.Push(
                    remote,
                    $"{PushRef}:refs/heads/{branch}",
                    new PushOptions
                    {
                        CredentialsProvider = credentials is null ? null : (requestUrl, _, _) => CredentialsFor(requestUrl, credentials),
                        OnPushStatusError = error => refused = error.Message,
                    });
            }
            catch (NonFastForwardException ex)
            {
                throw new GitPushRejectedException(ex.Message);
            }
            catch (LibGit2SharpException ex)
            {
                cancellationToken.ThrowIfCancellationRequested();
                LogPushFailed(remote.Url, ex.Message);
                throw IsMoved(ex.Message)
                    ? new GitPushRejectedException(ex.Message)
                    : new DeploymentFailedException($"Pushing to {remote.Url} failed: {ex.Message}");
            }
            finally
            {
                repository.Refs.Remove(PushRef);
            }

            if (refused is not null)
            {
                LogPushFailed(remote.Url, refused);
                throw IsMoved(refused)
                    ? new GitPushRejectedException(refused)
                    : new DeploymentFailedException($"The git server refused the push to {branch}: {refused}. Check that the push token may write to the branch.");
            }

            repository.Refs.Add($"refs/remotes/{RemoteName}/{branch}", commit.Id, allowOverwrite: true);
            return true;
        }, cancellationToken);

    private static bool IsMoved(string message) =>
        message.Contains("fast-forward", StringComparison.OrdinalIgnoreCase)
        || message.Contains("fetch first", StringComparison.OrdinalIgnoreCase)
        || message.Contains("stale", StringComparison.OrdinalIgnoreCase);

    /// <param name="cacheKey">Name of the bare clone's directory, as for <see cref="FetchAsync(string, string, GitCredentials?, BranchName, CancellationToken, bool)"/>.</param>
    internal Task<CommitSignatureData?> ReadSignatureAsync(string cacheKey, CommitSha sha, CancellationToken cancellationToken) =>
        WithLockAsync(cacheKey, () =>
        {
            using var repository = OpenFetched(cacheKey, sha, out var commit);
            try
            {
                var info = Commit.ExtractSignature(repository, commit.Id);

                // LibGit2Sharp hands the signed object over as a string; git writes commit objects in UTF-8, and a
                // commit in another encoding then simply fails to verify.
                return new CommitSignatureData(info.Signature, Encoding.UTF8.GetBytes(info.SignedData));
            }
            catch (NotFoundException)
            {
                return (CommitSignatureData?)null;
            }
        }, cancellationToken);

    internal Task<bool> DescendsFromAsync(string cacheKey, CommitSha sha, CommitSha ancestorSha, CancellationToken cancellationToken) =>
        WithLockAsync(cacheKey, () =>
        {
            using var repository = OpenFetched(cacheKey, sha, out var commit);
            if (commit.Sha == ancestorSha.Value)
            {
                return true;
            }

            // An ancestor the clone does not have, e.g. from the stack's previous repository, is not an ancestor.
            return repository.Lookup<Commit>(ancestorSha.Value) is { } ancestor
                && repository.ObjectDatabase.FindMergeBase(commit, ancestor)?.Sha == ancestor.Sha;
        }, cancellationToken);

    private Repository OpenFetched(string cacheKey, CommitSha sha, out Commit commit)
    {
        var path = CachePath(cacheKey);
        if (!Repository.IsValid(path))
        {
            throw new DeploymentFailedException($"Commit {sha.Short} has not been fetched.");
        }

        var repository = new Repository(path);
        var found = repository.Lookup<Commit>(sha.Value);
        if (found is null)
        {
            repository.Dispose();
            throw new DeploymentFailedException($"Commit {sha.Short} has not been fetched.");
        }

        commit = found;
        return repository;
    }

    public async Task ForgetAsync(RepositoryId repositoryId, CancellationToken cancellationToken)
    {
        var cacheKey = repositoryId.ToString();
        try
        {
            await WithLockAsync(
                cacheKey,
                () =>
                {
                    var path = CachePath(cacheKey);
                    if (Directory.Exists(path))
                    {
                        DeleteClone(path);
                    }

                    return true;
                },
                cancellationToken);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LogCloneNotDeleted(e, repositoryId);
        }
    }

    /// <param name="cacheKey">Name of the bare clone's directory; one per repository.</param>
    /// <param name="url">Any URL or path libgit2 accepts; tests use local paths.</param>
    /// <param name="detailedErrors">
    /// Show libgit2's error in the deployment log. Only for hosts an administrator chose: for any other host the
    /// details would tell an editor what answers on the network.
    /// </param>
    internal Task<CommitSha> FetchAsync(
        string cacheKey,
        string url,
        GitCredentials? credentials,
        BranchName branch,
        CancellationToken cancellationToken,
        bool detailedErrors = true) =>
        WithLockAsync(cacheKey, () => Fetch(cacheKey, url, credentials, branch, detailedErrors, cancellationToken), cancellationToken);

    /// <param name="cacheKey">Name of the bare clone's directory, as passed to <see cref="FetchAsync(string, string, GitCredentials?, BranchName, CancellationToken, bool)"/>.</param>
    internal Task<GitSnapshot> ReadAsync(
        string cacheKey, CommitSha commit, string directory, long maxBytes, CancellationToken cancellationToken) =>
        WithLockAsync(cacheKey, () => Read(cacheKey, commit, directory, maxBytes, cancellationToken), cancellationToken);

    /// <summary>
    /// Answers libgit2's request for credentials only under the connection's URL prefix (ADR-0006): a server that
    /// redirects the fetch elsewhere, even on the same host, must not receive the token.
    /// </summary>
    internal static Credentials CredentialsFor(string requestUrl, GitCredentials credentials)
    {
        if (!Uri.TryCreate(requestUrl, UriKind.Absolute, out var request)
            || request.Scheme != Uri.UriSchemeHttps
            || request.AbsolutePath.Contains('%', StringComparison.Ordinal)
            || !GitUrl.Covers(credentials.Scope, request))
        {
            // LibGit2Sharp turns an exception from the callback into a failed fetch with this message.
            throw new InvalidOperationException($"The access token is only sent under {credentials.Scope} over HTTPS.");
        }

        return new UsernamePasswordCredentials { Username = credentials.UserName, Password = credentials.Token };
    }

    private async Task<T> WithLockAsync<T>(string cacheKey, Func<T> work, CancellationToken cancellationToken)
    {
        var gate = locks.GetOrAdd(cacheKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(work, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    private string CachePath(string cacheKey) => Path.GetFullPath(Path.Combine(options.Value.CacheDirectory, cacheKey));

    private CommitSha Fetch(
        string cacheKey, string url, GitCredentials? credentials, BranchName branch, bool detailedErrors, CancellationToken cancellationToken)
    {
        var path = CachePath(cacheKey);
        if (!Repository.IsValid(path))
        {
            Directory.CreateDirectory(path);
            Repository.Init(path, isBare: true);
        }

        using var repository = new Repository(path);
        var trackingRef = $"refs/remotes/{RemoteName}/{branch}";
        try
        {
            // The URL is set before each fetch, so a changed repository URL takes effect at once.
            var remote = repository.Network.Remotes[RemoteName];
            if (remote is null)
            {
                repository.Network.Remotes.Add(RemoteName, url);
            }
            else if (remote.Url != url)
            {
                repository.Network.Remotes.Update(RemoteName, r => r.Url = url);
            }

            // Only the stack's branch is fetched. Prune deletes its tracking ref when the branch is gone,
            // instead of deploying the last commit the cache knows.
            Commands.Fetch(
                repository,
                RemoteName,
                [$"+refs/heads/{branch}:{trackingRef}"],
                new FetchOptions
                {
                    Prune = true,
                    TagFetchMode = TagFetchMode.None,
                    OnTransferProgress = _ => !cancellationToken.IsCancellationRequested,
                    CredentialsProvider = credentials is null
                        ? null
                        : (requestUrl, _, _) => CredentialsFor(requestUrl, credentials),
                },
                logMessage: null);
        }
        catch (LibGit2SharpException ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LogFetchFailed(url, ex.Message);

            // libgit2 retries a rejected token several times and then reports the replays, not the rejection.
            var authentication = ex.Message.Contains("authentication", StringComparison.OrdinalIgnoreCase);
            var hint = !authentication ? ""
                : credentials is null ? " The repository may be private: add it under a git connection with a token."
                : " Check the access token of the repository's connection and its permissions.";
            var reason = detailedErrors ? ex.Message
                : authentication ? "authentication required"
                : "the server could not be reached or did not answer as a git server";
            throw new DeploymentFailedException($"Fetching {url} failed: {reason}.{hint}");
        }

        var commit = repository.Refs[trackingRef]?.ResolveToDirectReference()?.Target as Commit
            ?? throw new DeploymentFailedException($"Branch '{branch}' does not exist in {url}.");
        var sha = CommitSha.Parse(commit.Sha);
        repository.Dispose();
        EnsureCacheSize(path, url);
        return sha;
    }

    /// <summary>Deletes a clone over <see cref="GitOptions.MaxCacheBytes"/>; it would be fetched whole again next time.</summary>
    private void EnsureCacheSize(string path, string url)
    {
        var limit = options.Value.MaxCacheBytes;
        var size = new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        if (size <= limit)
        {
            return;
        }

        LogCacheTooLarge(url, size, limit);
        DeleteClone(path);
        throw new DeploymentFailedException(
            $"The repository {url} takes {size / (1024 * 1024)} MiB, more than the aggregator keeps for one repository " +
            $"({limit / (1024 * 1024)} MiB). Keep large files out of it, or raise Git:MaxCacheBytes.");
    }

    private static void DeleteClone(string path)
    {
        // Git writes object files read-only, which Directory.Delete refuses on Windows.
        foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories))
        {
            file.Attributes = FileAttributes.Normal;
        }

        Directory.Delete(path, recursive: true);
    }

    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "Pushing to {Url} failed: {Reason}")]
    private partial void LogPushFailed(string url, string reason);

    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "Fetching {Url} failed: {Reason}")]
    private partial void LogFetchFailed(string url, string reason);

    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "The clone of {Url} takes {Size} bytes, over the limit of {Limit}; deleted it")]
    private partial void LogCacheTooLarge(string url, long size, long limit);

    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "Could not delete the cached clone of removed repository {RepositoryId}")]
    private partial void LogCloneNotDeleted(Exception exception, RepositoryId repositoryId);

    private GitSnapshot Read(string cacheKey, CommitSha sha, string directory, long maxBytes, CancellationToken cancellationToken)
    {
        var path = CachePath(cacheKey);
        if (!Repository.IsValid(path))
        {
            throw new DeploymentFailedException($"Commit {sha.Short} has not been fetched.");
        }

        using var repository = new Repository(path);
        var commit = repository.Lookup<Commit>(sha.Value)
            ?? throw new DeploymentFailedException($"Commit {sha.Short} has not been fetched.");

        var tree = commit.Tree;
        if (directory.Length > 0)
        {
            tree = commit.Tree[directory]?.Target as Tree
                ?? throw new DeploymentFailedException($"Directory '{directory}' does not exist at commit {commit.Sha[..7]}.");
        }

        var reader = new TreeReader(maxBytes, directory, cancellationToken);
        reader.Read(tree, prefix: "");
        return new GitSnapshot(sha, reader.Files, reader.Skipped, OuterAttributes(commit, directory), commit.MessageShort);
    }

    /// <summary>The .gitattributes of the root and of each directory between it and the stack's directory.</summary>
    private static List<GitAttributesFile> OuterAttributes(Commit commit, string directory)
    {
        var files = new List<GitAttributesFile>();
        if (directory.Length == 0)
        {
            return files;
        }

        var segments = directory.Split('/');
        for (var depth = 0; depth < segments.Length; depth++)
        {
            var parent = string.Join('/', segments[..depth]);
            var path = parent.Length == 0 ? GitAttributes.FileName : $"{parent}/{GitAttributes.FileName}";
            if (commit.Tree[path]?.Target is Blob { Size: <= MaxAttributesBytes } blob)
            {
                files.Add(new GitAttributesFile(parent, blob.GetContentText()));
            }
        }

        return files;
    }

    private const long MaxAttributesBytes = 64 * 1024;

    private sealed class TreeReader(long maxBytes, string directory, CancellationToken cancellationToken)
    {
        private long totalBytes;

        public List<SourceFile> Files { get; } = [];

        public List<string> Skipped { get; } = [];

        public void Read(Tree tree, string prefix)
        {
            foreach (var entry in tree)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relative = prefix + entry.Name;
                switch (entry.TargetType)
                {
                    case TreeEntryTargetType.Tree:
                        Read((Tree)entry.Target, relative + "/");
                        break;
                    case TreeEntryTargetType.Blob when entry.Mode != Mode.SymbolicLink
                        && StackFilePath.TryParse(relative, out var filePath):
                        Files.Add(new SourceFile(filePath, ReadBlob((Blob)entry.Target), entry.Mode == Mode.ExecutableFile));
                        break;
                    default:
                        // Symbolic links could point outside the stack directory; submodules are other repositories.
                        Skipped.Add(relative);
                        break;
                }
            }
        }

        private byte[] ReadBlob(Blob blob)
        {
            // Checked before reading, so a huge file is never loaded into memory.
            totalBytes += blob.Size;
            if (totalBytes > maxBytes)
            {
                var where = directory.Length == 0 ? "the repository root" : $"'{directory}'";
                throw new DeploymentFailedException(
                    $"Files in {where} exceed the bundle limit of {maxBytes / 1024} KiB. " +
                    $"Keep only the stack's files in the directory of its compose file.");
            }

            using var content = blob.GetContentStream();
            using var buffer = new MemoryStream((int)blob.Size);
            content.CopyTo(buffer);
            return buffer.ToArray();
        }
    }
}
