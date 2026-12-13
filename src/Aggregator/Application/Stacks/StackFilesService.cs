using System.Text;
using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Application.Deployments;
using ContainerForest.Aggregator.Application.Environments;
using ContainerForest.Aggregator.Application.Repositories;
using ContainerForest.Aggregator.Application.Secrets;
using ContainerForest.Aggregator.Domain.Access;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Environments;
using ContainerForest.Aggregator.Domain.Repositories;
using ContainerForest.Aggregator.Domain.Stacks;

namespace ContainerForest.Aggregator.Application.Stacks;

/// <summary>What the Compose tab may show of a file.</summary>
public enum StackFileKind
{
    /// <summary>UTF-8 text: shown.</summary>
    Text,

    /// <summary>Not UTF-8 text: listed only.</summary>
    Binary,

    /// <summary>A sops file: listed; revealed through the stack's secrets (ADR-0020).</summary>
    Encrypted,

    /// <summary>The forest git filter should encrypt it, yet it is plain in git: listed only, as it was meant to be secret.</summary>
    Unencrypted,

    /// <summary>Larger than <see cref="StackFilesService.MaxTextBytes"/>: listed only.</summary>
    TooLarge,
}

/// <param name="Path">Relative to the stack's directory.</param>
/// <param name="RepositoryPath">From the repository root, as the secrets API takes it.</param>
public sealed record StackFileEntry(string Path, string RepositoryPath, long Size, StackFileKind Kind, bool IsExecutable);

/// <param name="Commit">The commit the files are listed at: the deployed commit unless another was asked for.</param>
/// <param name="CommitsAhead">Of the head over the deployed commit, as <see cref="StackBranchStatus"/> counts them.</param>
/// <param name="Directory">The stack's directory in the repository; empty for the root.</param>
/// <param name="ComposeFile">The compose file's name in the directory.</param>
/// <param name="Skipped">Entries of the directory that are not deployed as files: links, submodules.</param>
/// <param name="Compose">The compose file at the commit; null when it is not a YAML mapping.</param>
public sealed record StackFileTree(
    CommitSha Commit,
    string? Subject,
    CommitSha Head,
    CommitSha? DeployedCommit,
    int? CommitsAhead,
    bool MoreAhead,
    string Directory,
    string ComposeFile,
    IReadOnlyList<StackFileEntry> Files,
    IReadOnlyList<string> Skipped,
    StackComposeModel? Compose,
    StackFileEditing? Editing = null);

/// <summary>Whether the user may edit the stack's files here (ADR-0028).</summary>
/// <param name="Unavailable">Why nobody can edit them here now, for a user who may deploy; null when they can.</param>
/// <param name="NeedsConfirmation">The stack requires signed commits, so an edit needs a fresh identity confirmation.</param>
public sealed record StackFileEditing(bool CanEdit, string? Unavailable, bool NeedsConfirmation);

/// <param name="Text">The content for <see cref="StackFileKind.Text"/>; null otherwise.</param>
public sealed record StackFileContent(StackFileEntry File, CommitSha Commit, string? Text, FileCommit? LastCommit);

/// <summary>Where a mount's source is, as the Compose tab tells them apart.</summary>
public enum StackMountKind
{
    /// <summary>A file or directory of the stack in git: it can be opened.</summary>
    Repository,

    /// <summary>A sops file of the stack, which the agent puts on tmpfs.</summary>
    Secret,

    /// <summary>A path in the stack's directory that git does not have: data the containers write.</summary>
    RuntimeData,

    /// <summary>A path on the host outside the stack's directory.</summary>
    HostPath,

    /// <summary>A named or anonymous volume.</summary>
    Volume,

    Tmpfs,

    /// <summary>A secret or config compose takes from elsewhere (external, environment, inline content).</summary>
    External,

    /// <summary>Its path has variables, known only on the host.</summary>
    Interpolated,
}

/// <param name="Type">As compose says it: bind, volume, tmpfs, secret, config, env_file, label_file.</param>
/// <param name="RepositoryPath">For <see cref="StackMountKind.Repository"/> and <see cref="StackMountKind.Secret"/>: the file or directory from the repository root.</param>
/// <param name="Files">For a directory in git: how many of the stack's files are in it.</param>
/// <param name="Line">1-based line in the compose file.</param>
public sealed record StackMount(
    string Service,
    string Type,
    string? Source,
    string? Target,
    bool ReadOnly,
    StackMountKind Kind,
    string? RepositoryPath,
    bool IsDirectory,
    int Files,
    int Line);

public sealed record StackServiceModel(
    string Name,
    int Line,
    string? Image,
    int ImageLine,
    string? Restart,
    bool HasHealthcheck,
    IReadOnlyList<string> Ports,
    IReadOnlyList<string> Networks,
    IReadOnlyList<ComposeHostOutline> Hosts);

/// <param name="Merged">Services may get more than is written (include, extends, merge keys): the model is incomplete.</param>
public sealed record StackComposeModel(
    IReadOnlyList<StackServiceModel> Services,
    IReadOnlyList<StackMount> Mounts,
    IReadOnlyList<string> Volumes,
    IReadOnlyList<ComposeNetworkOutline> Networks,
    bool Merged);

public enum StackFileChangeKind
{
    Added,
    Removed,
    Modified,
}

/// <param name="Before">The text at the deployed commit; null when the file is not text there or is absent.</param>
/// <param name="After">The text at the head; null when the file is not text there or is absent.</param>
public sealed record StackFileChange(
    string Path,
    string RepositoryPath,
    StackFileChangeKind Change,
    StackFileKind Kind,
    string? Before,
    string? After);

public enum StackChangeEffectKind
{
    Create,
    Remove,
    Recreate,
    Restart,
}

/// <param name="Reason">"definition", "image", "file" (with <paramref name="File"/>), "restartOnFileChange".</param>
public sealed record StackChangeEffect(string Service, StackChangeEffectKind Kind, string Reason, string? File = null);

/// <param name="From">The deployed commit; null when nothing was deployed, and then nothing is compared.</param>
/// <param name="Commits">Newest first, at most <see cref="StackFilesService.MaxChangeCommits"/>.</param>
/// <param name="EffectsPartial">The compose file has include or extends, or could not be read: the effects may be incomplete.</param>
public sealed record StackChanges(
    CommitSha? From,
    CommitSha To,
    IReadOnlyList<FileCommit> Commits,
    bool MoreCommits,
    IReadOnlyList<StackFileChange> Files,
    IReadOnlyList<StackChangeEffect> Effects,
    IReadOnlyList<string> NewVolumes,
    bool EffectsPartial);

public enum StackDriftState
{
    /// <summary>The file on the host differs from the deployed commit.</summary>
    Changed,

    /// <summary>The deployed commit has it, the host does not.</summary>
    Missing,

    /// <summary>A directory or a link is where the file should be.</summary>
    NotAFile,

    /// <summary>The host has a file the deployed commit does not: the files of another deployment.</summary>
    NotInCommit,
}

public sealed record StackDriftFile(string Path, StackDriftState State);

/// <param name="Commit">The deployed commit the host is compared with; null when nothing was deployed.</param>
/// <summary>Why the files on the host were not compared.</summary>
public enum StackDriftUnavailable
{
    NotDeployed,
    Offline,
    AgentTooOld,
    AgentFailed,
    NotOnHost,
    CommitUnreadable,
}

/// <param name="Unavailable">Why nothing was compared; null when it was.</param>
/// <param name="Detail">The error behind <see cref="StackDriftUnavailable.AgentFailed"/> or <see cref="StackDriftUnavailable.CommitUnreadable"/>.</param>
public sealed record StackDrift(
    CommitSha? Commit, bool Checked, StackDriftUnavailable? Unavailable, string? Detail, int FilesChecked, IReadOnlyList<StackDriftFile> Files);

/// <summary>
/// The stack's Compose tab: its files in git at the deployed commit (or another of its branch), the compose file's
/// services and mounts, what the branch head would change, and which deployed files differ on the host. Anyone who
/// sees the stack may read them, as they read its history; sops files and files the git filter should have encrypted
/// are only listed, and are revealed through <see cref="StackSecretsService"/>.
/// </summary>
public sealed class StackFilesService(
    CurrentActor currentActor,
    IEnvironmentRepository environments,
    IStackRepository stacks,
    IRoleAssignmentRepository roleAssignments,
    IGitRepositoryRepository repositories,
    IGitConnectionRepository connections,
    IGitSource git,
    ICommitInspector inspector,
    IComposeOutliner outliner,
    IAgentChannel agents,
    ISecretProtector protector,
    DeploymentOptions deploymentOptions)
{
    /// <summary>Text files up to this size are shown; larger ones only listed.</summary>
    public const int MaxTextBytes = 512 * 1024;

    public const int MaxChangeCommits = 50;

    /// <exception cref="NotFoundException">No such stack visible to the user, or the commit is not on its branch.</exception>
    /// <exception cref="DomainConflictException">The repository cannot be fetched, or the stack's directory cannot be read at the commit.</exception>
    public async Task<StackFileTree> ListAsync(StackId stackId, CommitSha? commit, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync(stackId, cancellationToken);
        var head = await FetchAsync(loaded, cancellationToken);
        var at = await ResolveAsync(loaded, head, commit, cancellationToken);
        var snapshot = await ReadAsync(loaded, at, cancellationToken);
        var files = Entries(loaded.Stack, snapshot);
        var (ahead, more) = await AheadAsync(loaded, head, cancellationToken);
        return new StackFileTree(
            at, snapshot.Subject, head, loaded.Stack.DeployedCommit, ahead, more,
            loaded.Stack.ComposePath.Directory, loaded.Stack.ComposePath.FileName,
            files.Values.OrderBy(f => f.Entry.Path, StringComparer.Ordinal).Select(f => f.Entry).ToList(),
            snapshot.SkippedPaths,
            Model(loaded.Stack, snapshot, files),
            Editing(loaded));
    }

    /// <exception cref="NotFoundException">No such stack, commit on its branch, or file at the commit.</exception>
    public async Task<StackFileContent> ReadAsync(StackId stackId, string path, CommitSha? commit, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync(stackId, cancellationToken);
        var head = await FetchAsync(loaded, cancellationToken);
        var at = await ResolveAsync(loaded, head, commit, cancellationToken);
        var snapshot = await ReadAsync(loaded, at, cancellationToken);
        var files = Entries(loaded.Stack, snapshot);
        if (!files.TryGetValue(path, out var file))
        {
            throw new NotFoundException("File", path);
        }

        var last = await inspector.HistoryAsync(loaded.Repository, at, file.Entry.RepositoryPath, 1, cancellationToken);
        return new StackFileContent(
            file.Entry, at, file.Entry.Kind == StackFileKind.Text ? Decode(file.Content) : null, last.FirstOrDefault());
    }

    /// <summary>What deploying the branch head would change against the deployed commit.</summary>
    public async Task<StackChanges> ChangesAsync(StackId stackId, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync(stackId, cancellationToken);
        var head = await FetchAsync(loaded, cancellationToken);
        if (loaded.Stack.DeployedCommit is not { } deployed || deployed == head)
        {
            return new StackChanges(loaded.Stack.DeployedCommit, head, [], false, [], [], [], false);
        }

        IReadOnlyList<FileCommit>? commits;
        GitSnapshot before;
        try
        {
            commits = await inspector.CommitsSinceAsync(loaded.Repository, head, deployed, MaxChangeCommits + 1, cancellationToken);
            before = await git.ReadAsync(loaded.Repository, deployed, loaded.Stack.ComposePath.Directory, deploymentOptions.MaxBundleBytes, cancellationToken);
        }
        catch (DeploymentFailedException ex)
        {
            throw new DomainConflictException($"The deployed commit {deployed.Short} cannot be compared: {ex.Message}");
        }

        var after = await ReadAsync(loaded, head, cancellationToken);
        var old = Entries(loaded.Stack, before);
        var next = Entries(loaded.Stack, after);
        var changes = new List<StackFileChange>();
        foreach (var path in old.Keys.Union(next.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var a = old.GetValueOrDefault(path);
            var b = next.GetValueOrDefault(path);
            if (a is not null && b is not null && a.Content.AsSpan().SequenceEqual(b.Content) && a.Entry.IsExecutable == b.Entry.IsExecutable)
            {
                continue;
            }

            var entry = (b ?? a)!.Entry;
            var kind = a?.Entry.Kind is StackFileKind.Encrypted or StackFileKind.Unencrypted ? a.Entry.Kind : entry.Kind;
            changes.Add(new StackFileChange(
                path,
                entry.RepositoryPath,
                a is null ? StackFileChangeKind.Added : b is null ? StackFileChangeKind.Removed : StackFileChangeKind.Modified,
                kind,
                a is { Entry.Kind: StackFileKind.Text } && kind == StackFileKind.Text ? Decode(a.Content) : null,
                b is { Entry.Kind: StackFileKind.Text } && kind == StackFileKind.Text ? Decode(b.Content) : null));
        }

        var (effects, volumes, partial) = Effects(outliner, loaded.Stack, old, next, changes);
        return new StackChanges(
            deployed,
            head,
            commits is null ? [] : commits.Take(MaxChangeCommits).ToList(),
            commits is null || commits.Count > MaxChangeCommits,
            changes,
            effects,
            volumes,
            partial);
    }

    /// <summary>Which of the stack's deployed files differ on the host from the deployed commit.</summary>
    public async Task<StackDrift> DriftAsync(StackId stackId, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync(stackId, cancellationToken);
        if (loaded.Stack.DeployedCommit is not { } deployed)
        {
            return new StackDrift(null, false, StackDriftUnavailable.NotDeployed, null, 0, []);
        }

        if (!agents.IsOnline(loaded.Stack.EnvironmentId))
        {
            return new StackDrift(deployed, false, StackDriftUnavailable.Offline, null, 0, []);
        }

        IReadOnlyList<HostStackFile>? host;
        try
        {
            host = await agents.HashStackFilesAsync(loaded.Stack.EnvironmentId, loaded.Stack.Name, cancellationToken);
        }
        catch (AgentCommandFailedException ex) when (ex.Kind == AgentErrorKind.Unsupported)
        {
            return new StackDrift(deployed, false, StackDriftUnavailable.AgentTooOld, null, 0, []);
        }
        catch (AgentException ex)
        {
            return new StackDrift(deployed, false, StackDriftUnavailable.AgentFailed, ex.Message, 0, []);
        }

        if (host is null)
        {
            return new StackDrift(deployed, false, StackDriftUnavailable.NotOnHost, null, 0, []);
        }

        GitSnapshot snapshot;
        try
        {
            snapshot = await git.ReadAsync(loaded.Repository, deployed, loaded.Stack.ComposePath.Directory, deploymentOptions.MaxBundleBytes, cancellationToken);
        }
        catch (DeploymentFailedException ex)
        {
            return new StackDrift(deployed, false, StackDriftUnavailable.CommitUnreadable, ex.Message, 0, []);
        }

        // As the bundle has them: the compose file is compose.yaml, and sops files are secrets the agent does not hash.
        var composeName = loaded.Stack.ComposePath.FileName;
        var expected = snapshot.Files
            .Where(f => !SopsFile.IsEncrypted(f.Path, f.Content))
            .ToDictionary(
                f => f.Path.Value == composeName ? StackBundle.ComposeFileName : f.Path.Value,
                f => GitObjects.BlobSha(f.Content),
                StringComparer.Ordinal);
        string Shown(string path) => path == StackBundle.ComposeFileName ? composeName : path;

        var drifted = new List<StackDriftFile>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in host)
        {
            seen.Add(file.Path);
            if (!expected.TryGetValue(file.Path, out var sha))
            {
                drifted.Add(new StackDriftFile(Shown(file.Path), StackDriftState.NotInCommit));
                continue;
            }

            var state = file.State switch
            {
                HostFileState.Present when file.BlobSha != sha => StackDriftState.Changed,
                HostFileState.Missing => StackDriftState.Missing,
                HostFileState.NotAFile => StackDriftState.NotAFile,
                _ => (StackDriftState?)null,
            };
            if (state is { } s)
            {
                drifted.Add(new StackDriftFile(Shown(file.Path), s));
            }
        }

        drifted.AddRange(expected.Keys.Where(p => !seen.Contains(p)).Select(p => new StackDriftFile(Shown(p), StackDriftState.Missing)));
        return new StackDrift(
            deployed, true, null, null, expected.Count,
            drifted.OrderBy(d => d.Path, StringComparer.Ordinal).ToList());
    }

    internal static (List<StackChangeEffect> Effects, List<string> Volumes, bool Partial) Effects(
        IComposeOutliner outliner,
        Stack stack,
        Dictionary<string, LoadedFile> old,
        Dictionary<string, LoadedFile> next,
        List<StackFileChange> changes)
    {
        var composeName = stack.ComposePath.FileName;
        var before = old.GetValueOrDefault(composeName) is { Entry.Kind: StackFileKind.Text } a ? outliner.Outline(Decode(a.Content)) : null;
        var after = next.GetValueOrDefault(composeName) is { Entry.Kind: StackFileKind.Text } b ? outliner.Outline(Decode(b.Content)) : null;
        if (after is null)
        {
            return ([], [], true);
        }

        var changed = changes.Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
        var effects = new List<StackChangeEffect>();
        var previous = before?.Services.ToDictionary(s => s.Name, StringComparer.Ordinal) ?? [];
        foreach (var service in after.Services)
        {
            if (!previous.TryGetValue(service.Name, out var was))
            {
                effects.Add(new StackChangeEffect(service.Name, StackChangeEffectKind.Create, "added"));
            }
            else if (was.Fingerprint != service.Fingerprint)
            {
                effects.Add(new StackChangeEffect(
                    service.Name, StackChangeEffectKind.Recreate, was.Image != service.Image ? "image" : "definition"));
            }
            else if (service.Files.Select(f => Normalize(f.Path)).FirstOrDefault(p => p is not null && changed.Contains(p)) is { } file)
            {
                // Compose puts env_file and label_file contents into the container's definition.
                effects.Add(new StackChangeEffect(service.Name, StackChangeEffectKind.Recreate, "file", file));
            }
        }

        var names = after.Services.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        effects.AddRange(previous.Keys.Where(n => !names.Contains(n)).Order(StringComparer.Ordinal)
            .Select(n => new StackChangeEffect(n, StackChangeEffectKind.Remove, "removed")));

        // The agent restarts the stack when any file other than the compose file changed (DeployStack.restart_on_file_change).
        if (stack.RestartOnFileChange && changed.Any(p => p != composeName))
        {
            var touched = effects.Select(e => e.Service).ToHashSet(StringComparer.Ordinal);
            effects.AddRange(after.Services.Where(s => !touched.Contains(s.Name))
                .Select(s => new StackChangeEffect(s.Name, StackChangeEffectKind.Restart, "restartOnFileChange")));
        }

        var oldVolumes = before?.Volumes.ToHashSet(StringComparer.Ordinal) ?? [];
        return (effects, after.Volumes.Where(v => !oldVolumes.Contains(v)).ToList(), after.Merged || before is null);
    }

    private StackComposeModel? Model(Stack stack, GitSnapshot snapshot, Dictionary<string, LoadedFile> files)
    {
        if (files.GetValueOrDefault(stack.ComposePath.FileName) is not { Entry.Kind: StackFileKind.Text } compose
            || outliner.Outline(Decode(compose.Content)) is not { } outline)
        {
            return null;
        }

        var mounts = new List<StackMount>();
        foreach (var service in outline.Services)
        {
            foreach (var mount in service.Mounts)
            {
                mounts.Add(Classify(stack, outline, service.Name, mount, files));
            }

            foreach (var file in service.Files)
            {
                var (kind, repositoryPath, isDirectory, count) = Locate(stack, file.Path, files);
                mounts.Add(new StackMount(service.Name, file.Kind, file.Path, null, true, kind, repositoryPath, isDirectory, count, file.Line));
            }
        }

        return new StackComposeModel(
            outline.Services.Select(s => new StackServiceModel(
                s.Name, s.Line, s.Image, s.ImageLine, s.Restart, s.HasHealthcheck, s.Ports, s.Networks, s.Hosts)).ToList(),
            mounts,
            outline.Volumes,
            outline.Networks,
            outline.Merged);
    }

    private static StackMount Classify(
        Stack stack, ComposeOutline outline, string service, ComposeMountOutline mount, Dictionary<string, LoadedFile> files)
    {
        StackMount Make(StackMountKind kind, string? repositoryPath = null, bool isDirectory = false, int count = 0) =>
            new(service, mount.Type, mount.Source, mount.Target, mount.ReadOnly, kind, repositoryPath, isDirectory, count, mount.Line);

        switch (mount.Type)
        {
            case "tmpfs":
                return Make(StackMountKind.Tmpfs);
            case "volume":
                return Make(StackMountKind.Volume);
            case "secret" or "config":
                var declared = mount.Type == "secret" ? outline.Secrets : outline.Configs;
                if (mount.Source is null || !declared.TryGetValue(mount.Source, out var file))
                {
                    return Make(StackMountKind.External);
                }

                var (fileKind, fileRepositoryPath, fileIsDirectory, fileCount) = Locate(stack, file, files);
                return Make(fileKind, fileRepositoryPath, fileIsDirectory, fileCount);
            default:
                if (mount.Source is null)
                {
                    return Make(StackMountKind.Volume);
                }

                var (kind, repositoryPath, isDirectory, count) = Locate(stack, mount.Source, files);
                return Make(kind, repositoryPath, isDirectory, count);
        }
    }

    /// <summary>Where a path compose resolves against the stack's directory is: in git, on the host, or written by containers.</summary>
    private static (StackMountKind Kind, string? RepositoryPath, bool IsDirectory, int Files) Locate(
        Stack stack, string source, Dictionary<string, LoadedFile> files)
    {
        if (source.Contains('$', StringComparison.Ordinal))
        {
            return (StackMountKind.Interpolated, null, false, 0);
        }

        if (source.StartsWith('/') || source.StartsWith('~') || Normalize(source) is not { } path)
        {
            return (StackMountKind.HostPath, null, false, 0);
        }

        if (path.Length == 0)
        {
            return (StackMountKind.RuntimeData, null, true, files.Count);
        }

        if (files.TryGetValue(path, out var file))
        {
            return (file.Entry.Kind == StackFileKind.Encrypted ? StackMountKind.Secret : StackMountKind.Repository,
                file.Entry.RepositoryPath, false, 1);
        }

        var inside = files.Values.Where(f => f.Entry.Path.StartsWith(path + "/", StringComparison.Ordinal)).ToList();
        if (inside.Count == 0)
        {
            return (StackMountKind.RuntimeData, null, false, 0);
        }

        var kind = inside.All(f => f.Entry.Kind == StackFileKind.Encrypted) ? StackMountKind.Secret : StackMountKind.Repository;
        return (kind, RepositoryPath(stack, path), true, inside.Count);
    }

    /// <summary>A relative path normalized inside the stack's directory ("" for the directory itself); null when it leads outside.</summary>
    private static string? Normalize(string source)
    {
        var parts = new List<string>();
        foreach (var segment in source.Replace('\\', '/').Split('/'))
        {
            switch (segment)
            {
                case "" or ".":
                    continue;
                case "..":
                    if (parts.Count == 0)
                    {
                        return null;
                    }

                    parts.RemoveAt(parts.Count - 1);
                    break;
                default:
                    parts.Add(segment);
                    break;
            }
        }

        return string.Join('/', parts);
    }

    internal static Dictionary<string, LoadedFile> Entries(Stack stack, GitSnapshot snapshot)
    {
        var directory = stack.ComposePath.Directory;
        var attributeFiles = (snapshot.OuterAttributes ?? [])
            .Concat(snapshot.Files
                .Where(f => f.Path.FileName == GitAttributes.FileName)
                .Select(f => new GitAttributesFile(Join(directory, f.Path.Directory), Decode(f.Content))));
        var attributes = new GitAttributes(attributeFiles);
        var entries = new Dictionary<string, LoadedFile>(StringComparer.Ordinal);
        foreach (var file in snapshot.Files)
        {
            var repositoryPath = RepositoryPath(stack, file.Path.Value);
            var kind = SopsFile.IsEncrypted(file.Path, file.Content) ? StackFileKind.Encrypted
                : attributes.IsFiltered(repositoryPath) ? StackFileKind.Unencrypted
                : file.Content.Length > MaxTextBytes ? StackFileKind.TooLarge
                : IsText(file.Content) ? StackFileKind.Text
                : StackFileKind.Binary;
            entries[file.Path.Value] = new LoadedFile(
                new StackFileEntry(file.Path.Value, repositoryPath, file.Content.Length, kind, file.IsExecutable), file.Content);
        }

        return entries;
    }

    internal static string RepositoryPath(Stack stack, string path) => Join(stack.ComposePath.Directory, path);

    private static string Join(string directory, string path) =>
        directory.Length == 0 ? path : path.Length == 0 ? directory : $"{directory}/{path}";

    private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);

    internal static bool IsText(byte[] content)
    {
        if (content.AsSpan().IndexOf((byte)0) >= 0)
        {
            return false;
        }

        try
        {
            Strict.GetCharCount(content);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    internal static string Decode(byte[] content)
    {
        var text = Encoding.UTF8.GetString(content);
        return text.Length > 0 && text[0] == '﻿' ? text[1..] : text;
    }

    private async Task<(int? Ahead, bool More)> AheadAsync(LoadedStack loaded, CommitSha head, CancellationToken cancellationToken)
    {
        if (loaded.Stack.DeployedCommit is not { } deployed)
        {
            return (null, false);
        }

        if (deployed == head)
        {
            return (0, false);
        }

        try
        {
            var messages = await inspector.MessagesSinceAsync(loaded.Repository, head, deployed, StackBranchService.MaxCommitsAhead, cancellationToken);
            return messages is not null
                ? (messages.Count, false)
                : (null, await inspector.DescendsFromAsync(loaded.Repository, head, deployed, cancellationToken));
        }
        catch (DeploymentFailedException)
        {
            return (null, false);
        }
    }

    /// <summary>The commit asked for, or the deployed commit, or the head; it must be on the branch.</summary>
    private async Task<CommitSha> ResolveAsync(LoadedStack loaded, CommitSha head, CommitSha? commit, CancellationToken cancellationToken)
    {
        if (commit is null)
        {
            // The deployed commit may be gone from the clone after the stack moved to another repository.
            return loaded.Stack.DeployedCommit is { } deployed && await OnBranchAsync(loaded, head, deployed, cancellationToken)
                ? deployed
                : head;
        }

        return await OnBranchAsync(loaded, head, commit, cancellationToken)
            ? commit
            : throw new NotFoundException("Commit", commit.Value);
    }

    private async Task<bool> OnBranchAsync(LoadedStack loaded, CommitSha head, CommitSha commit, CancellationToken cancellationToken)
    {
        try
        {
            return commit == head || await inspector.DescendsFromAsync(loaded.Repository, head, commit, cancellationToken);
        }
        catch (DeploymentFailedException)
        {
            return false;
        }
    }

    private async Task<GitSnapshot> ReadAsync(LoadedStack loaded, CommitSha commit, CancellationToken cancellationToken)
    {
        try
        {
            return await git.ReadAsync(loaded.Repository, commit, loaded.Stack.ComposePath.Directory, deploymentOptions.MaxBundleBytes, cancellationToken);
        }
        catch (DeploymentFailedException ex)
        {
            throw new DomainConflictException(ex.Message);
        }
    }

    private async Task<CommitSha> FetchAsync(LoadedStack loaded, CancellationToken cancellationToken)
    {
        try
        {
            return await git.FetchAsync(loaded.Repository, GitAccessResolver.ForFetch(loaded.Connection, protector), loaded.Stack.Branch, cancellationToken);
        }
        catch (DeploymentFailedException ex)
        {
            throw new DomainConflictException(ex.Message);
        }
    }

    private async Task<LoadedStack> LoadAsync(StackId stackId, CancellationToken cancellationToken)
    {
        var actor = await currentActor.GetAsync(cancellationToken);
        var stack = await stacks.FindAsync(stackId, cancellationToken);
        var environment = stack is null ? null : await environments.FindAsync(stack.EnvironmentId, cancellationToken);
        var assignments = await roleAssignments.ListForUserAsync(actor.Id, cancellationToken);
        if (stack is null || environment is null || !AccessPolicy.CanSee(actor, environment, stack, assignments))
        {
            throw new NotFoundException("Stack", stackId);
        }

        var repository = await repositories.GetAsync(stack.RepositoryId, cancellationToken);
        var connection = repository.ConnectionId is { } id ? await connections.FindAsync(id, cancellationToken) : null;
        if (!repository.IsUsableIn(environment.Id, connection))
        {
            throw new DomainConflictException(
                $"Environment '{environment.Name}' may not use repository '{repository.Name}' through its connection.");
        }

        return new LoadedStack(
            stack, environment, repository, connection,
            AccessPolicy.CanPerform(actor, environment, stack, assignments, Permission.Deploy));
    }

    private StackFileEditing Editing(LoadedStack loaded)
    {
        if (!loaded.CanDeploy)
        {
            return new StackFileEditing(false, null, false);
        }

        var unavailable = StackFileEditService.Unavailable(loaded.Stack, loaded.Repository, loaded.Connection, currentActor.ApiTokenId is not null);
        return new StackFileEditing(unavailable is null, unavailable, loaded.Stack.RequireSignedCommits);
    }

    private sealed record LoadedStack(
        Stack Stack, DockerEnvironment Environment, GitRepository Repository, GitConnection? Connection, bool CanDeploy);

    internal sealed record LoadedFile(StackFileEntry Entry, byte[] Content);
}
