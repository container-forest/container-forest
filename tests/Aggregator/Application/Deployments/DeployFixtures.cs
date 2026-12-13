using System.Text;
using ContainerForest.Aggregator.Application.Deployments;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Deployments;
using ContainerForest.Aggregator.Domain.Environments;
using ContainerForest.Aggregator.Domain.Policies;
using ContainerForest.Aggregator.Domain.Repositories;
using ContainerForest.Aggregator.Domain.Stacks;

namespace ContainerForest.Aggregator.Application.Tests.Deployments;

internal static class DeployFixtures
{
    public static readonly DateTimeOffset Now = new(2026, 9, 30, 12, 0, 0, TimeSpan.Zero);

    public static readonly CommitSha Commit = CommitSha.Parse("0123456789abcdef0123456789abcdef01234567");

    /// <param name="connection">The repository's connection; its URL prefix must cover https://git.example.com/infra.git.</param>
    public static DeployContext Context(
        string composePath = "compose.yaml",
        ImagePullPolicy pull = ImagePullPolicy.Missing,
        bool isSystem = false,
        GitConnection? connection = null,
        DockerEnvironment? environment = null,
        ComposePolicyMode policyMode = ComposePolicyMode.Off,
        UserId? requestedBy = null)
    {
        environment ??= DockerEnvironment.Create("prod", isPrivate: false, Now);
        var repository = GitRepository.Create("infra", "https://git.example.com/infra.git", connection, Now);
        var stack = Stack.Create(
            environment.Id,
            StackName.Parse("web"),
            repository.Id,
            BranchName.Parse("main"),
            StackFilePath.Parse(composePath),
            isSystem,
            Now);
        var deployment = Deployment.QueueManual(stack.Id, requestedBy ?? UserId.New(), "alice", pull, Now);
        var policy = ComposePolicy.Default(environment.Id);
        policy.Change(policyMode, ComposePolicy.DefaultDataRoot, ComposePolicy.DefaultSystemReadOnlyPaths, []);
        return new DeployContext(deployment, stack, environment, repository, new FixedTime(Now), connection, policy);
    }

    /// <summary>A context as it is after <see cref="Steps.GitFetchStep"/>.</summary>
    public static DeployContext Fetched(params SourceFile[] files) => Fetched("compose.yaml", files);

    public static DeployContext Fetched(string composePath, params SourceFile[] files) =>
        Fetched(ComposePolicyMode.Off, composePath, files);

    /// <summary>A context after the fetch step, in an environment whose compose policy is in <paramref name="mode"/>.</summary>
    public static DeployContext Fetched(ComposePolicyMode mode, string composePath, params SourceFile[] files)
    {
        var context = Context(composePath, policyMode: mode);
        context.Deployment.Start(Now);
        context.Deployment.ResolveCommit(Commit);
        context.Source = new GitSnapshot(Commit, files, []);
        return context;
    }

    /// <summary>Records a successful rollback of the stack to <paramref name="commit"/>, which holds the stack there.</summary>
    public static Deployment Hold(Stack stack, CommitSha commit)
    {
        var rollback = Deployment.QueueRollback(stack.Id, UserId.New(), "alice", commit, Now);
        rollback.Start(Now);
        rollback.ResolveCommit(commit);
        rollback.Succeed(Now);
        stack.RecordDeployment(rollback, withSecrets: false);
        return rollback;
    }

    public static SourceFile File(string path, string content = "", bool executable = false) =>
        new(StackFilePath.Parse(path), Encoding.UTF8.GetBytes(content), executable);

    public static IEnumerable<string> Lines(DeployContext context, DeploymentLogLevel level) =>
        context.Deployment.Log.Where(l => l.Level == level).Select(l => l.Text);
}

internal sealed class FakeGitSource : IGitSource
{
    public GitSnapshot Snapshot { get; set; } = new(DeployFixtures.Commit, [DeployFixtures.File("compose.yaml")], []);

    public string? RequestedDirectory { get; private set; }

    /// <summary>Thrown by <see cref="ReadAsync"/>, after the commit has been fetched.</summary>
    public Exception? ReadError { get; set; }

    public GitCredentials? FetchedWith => FetchedAccess?.Credentials;

    public GitAccess? FetchedAccess { get; private set; }

    public BranchName? FetchedBranch { get; private set; }

    /// <summary>Thrown by <see cref="FetchAsync"/>, as when the git server is unreachable.</summary>
    public Exception? FetchError { get; set; }

    public CommitSha? ReadCommit { get; private set; }

    /// <summary>Repositories whose clone <see cref="ForgetAsync"/> was asked to delete.</summary>
    public List<RepositoryId> Forgotten { get; } = [];

    public Task ForgetAsync(RepositoryId repositoryId, CancellationToken cancellationToken)
    {
        Forgotten.Add(repositoryId);
        return Task.CompletedTask;
    }

    public Task<CommitSha> FetchAsync(
        GitRepository repository, GitAccess access, BranchName branch, CancellationToken cancellationToken)
    {
        FetchedAccess = access;
        FetchedBranch = branch;
        return FetchError is null ? Task.FromResult(Snapshot.Commit) : Task.FromException<CommitSha>(FetchError);
    }

    public Task<GitSnapshot> ReadAsync(
        GitRepository repository, CommitSha commit, string directory, long maxBytes, CancellationToken cancellationToken)
    {
        RequestedDirectory = directory;
        ReadCommit = commit;
        return ReadError is null ? Task.FromResult(Snapshot) : Task.FromException<GitSnapshot>(ReadError);
    }
}

internal sealed class FakeComposeParser(params ComposeService[] services) : IComposeParser
{
    public ComposeFile Parse(string yaml) => new(services);
}

/// <summary>A step that records that it ran and optionally fails.</summary>
internal sealed class RecordingStep(string name, List<string> journal, Exception? failure = null) : IDeployStep
{
    public string Name => name;

    public Task ExecuteAsync(DeployContext context, CancellationToken cancellationToken)
    {
        journal.Add(name);
        return failure is null ? Task.CompletedTask : Task.FromException(failure);
    }
}

internal sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
