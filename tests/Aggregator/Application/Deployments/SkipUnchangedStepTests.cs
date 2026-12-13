using System.Text;
using ContainerForest.Aggregator.Application.Deployments;
using ContainerForest.Aggregator.Application.Deployments.Steps;
using ContainerForest.Aggregator.Application.Secrets;
using ContainerForest.Aggregator.Domain.Deployments;
using ContainerForest.Aggregator.Domain.Repositories;
using ContainerForest.Aggregator.Domain.Stacks;
using static ContainerForest.Aggregator.Application.Tests.Deployments.DeployFixtures;

namespace ContainerForest.Aggregator.Application.Tests.Deployments;

public class SkipUnchangedStepTests
{
    private static readonly CommitSha Deployed = CommitSha.Parse("1111111111111111111111111111111111111111");

    private const string Reencrypt = "secrets: re-encrypt\n\nForest-Reencrypt: true\n";

    private readonly FakeInspector inspector = new();
    private readonly FakeSopsDecryptor sops = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_push_that_only_re_encrypts_is_unchanged()
    {
        var context = PushContext("encrypted for new-key: TOKEN=x\nsops_version=3.13.3\n");
        inspector.Messages = [Reencrypt];
        inspector.Before["app/.env"] = "encrypted for new-key: TOKEN=x\nsops_version=1\n"u8.ToArray();
        inspector.Changed = [new ChangedPath("app/.env", false), new ChangedPath("other/.env", false)];

        await Step().ExecuteAsync(context, Ct);

        Assert.True(context.Deployment.Unchanged);
        Assert.Contains(Lines(context, DeploymentLogLevel.Info), l => l.Contains("only re-encrypts", StringComparison.Ordinal));
    }

    [Fact]
    public async Task New_values_deploy_even_with_the_trailer()
    {
        var context = PushContext("encrypted for new-key: TOKEN=y\nsops_version=3.13.3\n");
        inspector.Messages = [Reencrypt];
        inspector.Before["app/.env"] = "encrypted for new-key: TOKEN=x\nsops_version=1\n"u8.ToArray();
        inspector.Changed = [new ChangedPath("app/.env", false)];

        await Step().ExecuteAsync(context, Ct);

        Assert.False(context.Deployment.Unchanged);
        Assert.Contains(Lines(context, DeploymentLogLevel.Info), l => l.Contains("has new values", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("secrets: re-encrypt\n")]
    [InlineData("secrets: re-encrypt\n\nForest-Reencrypt: false\n")]
    public async Task Without_the_trailer_on_every_commit_nothing_is_checked(string message)
    {
        var context = PushContext("encrypted for new-key: TOKEN=x\nsops_version=3.13.3\n");
        inspector.Messages = [Reencrypt, message];
        inspector.Changed = [new ChangedPath("app/.env", false)];

        await Step().ExecuteAsync(context, Ct);

        Assert.False(context.Deployment.Unchanged);
        Assert.Empty(sops.Calls);
    }

    [Fact]
    public async Task Another_changed_file_of_the_stack_deploys()
    {
        var context = PushContext("encrypted for new-key: TOKEN=x\nsops_version=3.13.3\n");
        inspector.Messages = [Reencrypt];
        inspector.Changed = [new ChangedPath("app/compose.yaml", false)];
        inspector.Before["app/compose.yaml"] = "services: {}\n"u8.ToArray();

        await Step().ExecuteAsync(context, Ct);

        Assert.False(context.Deployment.Unchanged);
    }

    [Fact]
    public async Task A_deployment_started_by_hand_is_never_skipped()
    {
        var context = PushContext("encrypted for new-key: TOKEN=x\nsops_version=3.13.3\n", manual: true);
        inspector.Messages = [Reencrypt];
        inspector.Before["app/.env"] = "encrypted for new-key: TOKEN=x\nsops_version=1\n"u8.ToArray();
        inspector.Changed = [new ChangedPath("app/.env", false)];

        await Step().ExecuteAsync(context, Ct);

        Assert.False(context.Deployment.Unchanged);
    }

    [Fact]
    public void Recognizes_the_trailer()
    {
        Assert.True(SkipUnchangedStep.HasTrailer("x\n\nforest-reencrypt: TRUE\nSigned-off-by: a\n"));
        Assert.False(SkipUnchangedStep.HasTrailer("mentions Forest-Reencrypt: true in the middle of a line"));
    }

    private SkipUnchangedStep Step() => new(inspector, sops, new FakeSopsConfigReader());

    /// <summary>
    /// A push deployment of a stack in app/ that runs <see cref="Deployed"/>, after the decrypt step: its .env is a secret
    /// whose ciphertext at the new commit decrypts (with "new-key") to what <paramref name="ciphertext"/> says.
    /// </summary>
    private DeployContext PushContext(string ciphertext, bool manual = false)
    {
        var template = Context("app/compose.yaml");
        var stack = template.Stack;
        var previous = Deployment.QueueManual(stack.Id, Domain.Common.UserId.New(), "alice", ImagePullPolicy.Missing, Now);
        previous.Start(Now);
        previous.ResolveCommit(Deployed);
        previous.Succeed(Now);
        stack.RecordDeployment(previous, withSecrets: true);

        var deployment = manual
            ? Deployment.QueueManual(stack.Id, Domain.Common.UserId.New(), "alice", ImagePullPolicy.Missing, Now)
            : Deployment.QueueFromWebhook(stack.Id, Now);
        deployment.Start(Now);
        deployment.ResolveCommit(Commit);
        var plain = ciphertext[(ciphertext.IndexOf(": ", StringComparison.Ordinal) + 2)..ciphertext.IndexOf('\n', StringComparison.Ordinal)];
        return new DeployContext(deployment, stack, template.Environment, template.Repository, new FixedTime(Now), null, template.Policy)
        {
            Source = new GitSnapshot(
                Commit,
                [File("compose.yaml", "services: {}\n"), new SourceFile(StackFilePath.Parse(".env"), Encoding.UTF8.GetBytes(plain), false, IsSecret: true)],
                []),
            DecryptionIdentities = ["new-key"],
        };
    }

    private sealed class FakeInspector : ICommitInspector
    {
        public IReadOnlyList<string> Messages { get; set; } = [];

        public IReadOnlyList<ChangedPath> Changed { get; set; } = [];

        public Dictionary<string, byte[]> Before { get; } = [];

        public Task<IReadOnlyList<string>?> MessagesSinceAsync(GitRepository repository, CommitSha head, CommitSha since, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>?>(Messages);

        public Task<IReadOnlyList<FileCommit>?> CommitsSinceAsync(GitRepository repository, CommitSha head, CommitSha since, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<FileCommit>?>([]);

        public Task<IReadOnlyList<ChangedPath>> ChangedPathsAsync(GitRepository repository, CommitSha from, CommitSha to, CancellationToken cancellationToken) =>
            Task.FromResult(Changed);

        public Task<byte[]?> ReadFileAsync(GitRepository repository, CommitSha commit, string path, long maxBytes, CancellationToken cancellationToken) =>
            Task.FromResult(commit == Deployed ? Before.GetValueOrDefault(path) : null);

        public Task<bool> DescendsFromAsync(GitRepository repository, CommitSha commit, CommitSha ancestor, CancellationToken cancellationToken) =>
            Task.FromResult(true);

        public Task<CommitSignatureData?> ReadSignatureAsync(GitRepository repository, CommitSha commit, CancellationToken cancellationToken) =>
            Task.FromResult<CommitSignatureData?>(null);

        public Task<CommitDiff?> DiffAsync(GitRepository repository, CommitSha commit, string path, CancellationToken cancellationToken) =>
            Task.FromResult<CommitDiff?>(null);

        public Task<IReadOnlyList<FileCommit>> HistoryAsync(GitRepository repository, CommitSha head, string path, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<FileCommit>>([]);

        public Task<IReadOnlyList<RepositoryFile>> ReadFilesAsync(GitRepository repository, CommitSha commit, long maxBytesPerFile, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<RepositoryFile>>([]);
    }
}
