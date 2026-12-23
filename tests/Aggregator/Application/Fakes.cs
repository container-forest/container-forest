using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Application.Audit;
using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Application.Deployments;
using ContainerForest.Aggregator.Application.Environments;
using ContainerForest.Aggregator.Application.Images;
using ContainerForest.Aggregator.Application.Policies;
using ContainerForest.Aggregator.Application.Registries;
using ContainerForest.Aggregator.Application.Repositories;
using ContainerForest.Aggregator.Application.Secrets;
using ContainerForest.Aggregator.Application.Stacks;
using ContainerForest.Aggregator.Domain.Access;
using ContainerForest.Aggregator.Domain.Audit;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Deployments;
using ContainerForest.Aggregator.Domain.Environments;
using ContainerForest.Aggregator.Domain.Images;
using ContainerForest.Aggregator.Domain.Repositories;
using ContainerForest.Aggregator.Domain.Secrets;
using ContainerForest.Aggregator.Domain.Stacks;

namespace ContainerForest.Aggregator.Application.Tests;

internal class InMemoryRepository<TEntity, TId> : IRepository<TEntity, TId>
    where TEntity : Entity<TId>
    where TId : struct, IStronglyTypedId<TId>
{
    protected List<TEntity> Items { get; } = [];

    public Task<TEntity?> FindAsync(TId id, CancellationToken cancellationToken) =>
        Task.FromResult(Items.FirstOrDefault(e => e.Id.Equals(id)));

    public async Task<TEntity> GetAsync(TId id, CancellationToken cancellationToken) =>
        await FindAsync(id, cancellationToken) ?? throw new NotFoundException(typeof(TEntity).Name, id);

    public void Add(TEntity entity) => Items.Add(entity);

    public void Remove(TEntity entity) => Items.Remove(entity);
}

internal sealed class InMemoryUsers : InMemoryRepository<User, UserId>, IUserRepository
{
    public Task<User?> FindByUserNameAsync(string userName, CancellationToken cancellationToken) =>
        Task.FromResult(Items.FirstOrDefault(u => string.Equals(u.UserName, userName, StringComparison.OrdinalIgnoreCase)));

    public Task<IReadOnlyList<User>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<User>>(Items.OrderBy(u => u.UserName, StringComparer.OrdinalIgnoreCase).ToList());

    public Task<int> CountActiveAdministratorsAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Items.Count(u => u.IsAdmin && u.IsActive));
}

/// <summary>Accounts as passwords in memory; records which users had their sessions ended.</summary>
internal sealed class FakeAccountStore : IAccountStore
{
    public const int MinPasswordLength = 12;

    public Dictionary<UserId, string> Passwords { get; } = [];

    public Dictionary<UserId, string> UserNames { get; } = [];

    public Dictionary<UserId, DateTimeOffset> Lockouts { get; } = [];

    public List<UserId> EndedSessions { get; } = [];

    public Task CreateAsync(User user, string password, CancellationToken cancellationToken)
    {
        Validate(password);
        Passwords[user.Id] = password;
        UserNames[user.Id] = user.UserName;
        return Task.CompletedTask;
    }

    public Task RenameAsync(User user, CancellationToken cancellationToken)
    {
        UserNames[user.Id] = user.UserName;
        return Task.CompletedTask;
    }

    public Task SetPasswordAsync(User user, string password, CancellationToken cancellationToken)
    {
        Validate(password);
        Passwords[user.Id] = password;
        EndedSessions.Add(user.Id);
        return Task.CompletedTask;
    }

    public Task EndSessionsAsync(UserId userId, CancellationToken cancellationToken)
    {
        EndedSessions.Add(userId);
        return Task.CompletedTask;
    }

    public Task UnlockAsync(UserId userId, CancellationToken cancellationToken)
    {
        Lockouts.Remove(userId);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyDictionary<UserId, DateTimeOffset>> ListLockoutsAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<UserId, DateTimeOffset>>(Lockouts.Where(l => l.Value > now).ToDictionary());

    public HashSet<UserId> TwoFactor { get; } = [];

    public Task<IReadOnlySet<UserId>> ListTwoFactorAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<UserId>>(TwoFactor);

    private static void Validate(string password)
    {
        if (password.Length < MinPasswordLength)
        {
            throw new PasswordRejectedException([$"Passwords must be at least {MinPasswordLength} characters."]);
        }
    }
}

internal sealed class InMemoryEnvironments : InMemoryRepository<DockerEnvironment, EnvironmentId>, IEnvironmentRepository
{
    public Task<DockerEnvironment?> FindByEnrollmentTokenHashAsync(string tokenHash, CancellationToken cancellationToken) =>
        Task.FromResult(Items.FirstOrDefault(e => e.EnrollmentTokenHash == tokenHash));

    public Task<IReadOnlyList<DockerEnvironment>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DockerEnvironment>>(Items.ToList());

    public Task<bool> NameExistsAsync(string name, CancellationToken cancellationToken) =>
        Task.FromResult(Items.Any(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)));
}

internal sealed class InMemoryStacks : InMemoryRepository<Stack, StackId>, IStackRepository
{
    public Task<Stack?> FindByNameAsync(EnvironmentId environmentId, StackName name, CancellationToken cancellationToken) =>
        Task.FromResult(Items.FirstOrDefault(s => s.EnvironmentId == environmentId && s.Name == name));

    public Task<IReadOnlyList<Stack>> ListByEnvironmentAsync(EnvironmentId environmentId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Stack>>(Items.Where(s => s.EnvironmentId == environmentId).ToList());

    public Task<IReadOnlyList<Stack>> ListDeployedOnPushAsync(
        RepositoryId repositoryId, BranchName branch, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Stack>>(Items.Where(s => s.RepositoryId == repositoryId && s.Branch == branch && s.DeployOnPush).ToList());

    public Task<IReadOnlyList<Stack>> ListByRepositoryAsync(RepositoryId repositoryId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Stack>>(Items.Where(s => s.RepositoryId == repositoryId).ToList());
}

internal sealed class InMemoryDiscordLinks : InMemoryRepository<DiscordLink, UserId>, IDiscordLinkRepository
{
    public Task<DiscordLink?> FindByDiscordUserAsync(ulong discordUserId, CancellationToken cancellationToken) =>
        Task.FromResult(Items.FirstOrDefault(l => l.DiscordUserId == discordUserId));

    public Task<DiscordLink?> FindByCodeHashAsync(string codeHash, CancellationToken cancellationToken) =>
        Task.FromResult(Items.FirstOrDefault(l => l.PendingCodeHash == codeHash));
}

internal sealed class InMemoryApiTokens : InMemoryRepository<ApiToken, ApiTokenId>, IApiTokenRepository
{
    public Task<ApiToken?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken) =>
        Task.FromResult(Items.SingleOrDefault(t => t.TokenHash == tokenHash));

    public Task<IReadOnlyList<ApiToken>> ListForUserAsync(UserId userId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ApiToken>>(Items.Where(t => t.UserId == userId).OrderByDescending(t => t.CreatedAt).ToList());

    public Task<int> CountForUserAsync(UserId userId, CancellationToken cancellationToken) =>
        Task.FromResult(Items.Count(t => t.UserId == userId));
}

internal sealed class InMemoryCliAuthorizations : InMemoryRepository<CliAuthorization, CliAuthorizationId>, ICliAuthorizationRepository
{
    public int Count => Items.Count;

    public Task<CliAuthorization?> FindByDeviceCodeHashAsync(string deviceCodeHash, CancellationToken cancellationToken) =>
        Task.FromResult(Items.SingleOrDefault(a => a.DeviceCodeHash == deviceCodeHash));

    public Task<CliAuthorization?> FindByUserCodeHashAsync(string userCodeHash, CancellationToken cancellationToken) =>
        Task.FromResult(Items.SingleOrDefault(a => a.UserCodeHash == userCodeHash));

    public Task<int> CountUnexpiredAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        Task.FromResult(Items.Count(a => a.ExpiresAt > now));

    public Task RemoveExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        Items.RemoveAll(a => a.ExpiresAt <= now);
        return Task.CompletedTask;
    }
}

internal sealed class InMemoryRoleAssignments : InMemoryRepository<RoleAssignment, RoleAssignmentId>, IRoleAssignmentRepository
{
    public Task<IReadOnlyList<RoleAssignment>> ListForUserAsync(UserId userId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<RoleAssignment>>(Items.Where(a => a.UserId == userId).ToList());

    public Task<IReadOnlyList<RoleAssignment>> ListAllAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<RoleAssignment>>(Items.ToList());

    public Task<IReadOnlyList<RoleAssignment>> ListForEnvironmentAsync(EnvironmentId environmentId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<RoleAssignment>>(Items.Where(a => a switch
        {
            EnvironmentRoleAssignment e => e.EnvironmentId == environmentId,
            StackRoleAssignment s => s.EnvironmentId == environmentId,
            _ => false,
        }).ToList());
}

internal sealed class InMemoryGitRepositories : InMemoryRepository<GitRepository, RepositoryId>, IGitRepositoryRepository
{
    public Task<IReadOnlyList<GitRepository>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<GitRepository>>(Items.OrderBy(r => r.Name).ToList());

    public Task<IReadOnlyList<GitRepository>> ListByConnectionAsync(GitConnectionId connectionId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<GitRepository>>(Items.Where(r => r.ConnectionId == connectionId).ToList());
}

internal sealed class InMemoryGitConnections : InMemoryRepository<GitConnection, GitConnectionId>, IGitConnectionRepository
{
    public Task<IReadOnlyList<GitConnection>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<GitConnection>>(Items.OrderBy(c => c.Name).ToList());

    public Task<bool> NameExistsAsync(string name, GitConnectionId? except, CancellationToken cancellationToken) =>
        Task.FromResult(Items.Any(c => c.Id != except && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)));
}

internal sealed class InMemoryDeployments : InMemoryRepository<Deployment, DeploymentId>, IDeploymentRepository
{
    public IReadOnlyList<Deployment> All => Items;

    public Task<bool> HasUnfinishedAsync(StackId stackId, CancellationToken cancellationToken) =>
        Task.FromResult(Items.Any(d => d.StackId == stackId && !d.IsFinished));

    public Task<Deployment?> FindUnfinishedAsync(StackId stackId, CancellationToken cancellationToken) =>
        Task.FromResult(Items.FirstOrDefault(d => d.StackId == stackId && !d.IsFinished));

    public Task<IReadOnlyList<Deployment>> ListUnfinishedAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Deployment>>(Items.Where(d => !d.IsFinished).ToList());

    public Task<bool> WasApprovedAsync(StackId stackId, CommitSha commit, CancellationToken cancellationToken) =>
        Task.FromResult(Items.Any(d => d.StackId == stackId && d.Commit == commit
            && d.Endorsement == CommitEndorsement.ApprovedUnsigned && d.Status == DeploymentStatus.Succeeded));

    public Task<bool> HasSucceededAsync(StackId stackId, CommitSha commit, CancellationToken cancellationToken) =>
        Task.FromResult(Items.Any(d => d.StackId == stackId && d.Commit == commit && d.Status == DeploymentStatus.Succeeded));

    public Task<Deployment?> FindByNumberAsync(StackId stackId, int number, CancellationToken cancellationToken) =>
        Task.FromResult(Items.FirstOrDefault(d => d.StackId == stackId && d.Number == number));

    public Task<IReadOnlyList<DeploymentSummary>> ListByStackAsync(StackId stackId, int limit, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DeploymentSummary>>(Items
            .Where(d => d.StackId == stackId)
            .OrderByDescending(d => d.QueuedAt)
            .Take(limit)
            .Select(d => new DeploymentSummary(
                d.Id, d.Status, d.Trigger, d.PullPolicy, d.Commit, d.QueuedAt, d.StartedAt, d.FinishedAt, d.Error, CommitSubject: d.CommitSubject))
            .ToList());

    public Task<IReadOnlyList<StackDeploymentSummary>> ListRecentAsync(
        IReadOnlyCollection<StackId> stackIds, int limit, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<StackDeploymentSummary>>(Items
            .Where(d => stackIds.Contains(d.StackId))
            .OrderByDescending(d => d.QueuedAt)
            .Take(limit)
            .Select(Summary)
            .ToList());

    public Task<IReadOnlyList<StackDeploymentSummary>> ListLatestAsync(
        IReadOnlyCollection<StackId> stackIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<StackDeploymentSummary>>(Items
            .Where(d => stackIds.Contains(d.StackId))
            .GroupBy(d => d.StackId)
            .Select(g => Summary(g.MaxBy(d => d.Number)!))
            .ToList());

    private static StackDeploymentSummary Summary(Deployment d) => new(d.StackId, new DeploymentSummary(
        d.Id, d.Status, d.Trigger, d.PullPolicy, d.Commit, d.QueuedAt, d.StartedAt, d.FinishedAt, d.Error, Number: d.Number, CommitSubject: d.CommitSubject));
}

internal sealed class FakeDeploymentQueue : IDeploymentQueue
{
    public List<DeploymentId> Queued { get; } = [];

    public void Enqueue(DeploymentId id) => Queued.Add(id);
}

internal sealed class FakeCurrentUser : ICurrentUser
{
    public UserId? Id { get; set; }

    public AccessScope Scope { get; set; } = AccessScope.Full;

    public ApiTokenId? ApiTokenId { get; set; }

    /// <summary>Acts as the user through an API token with these limits.</summary>
    public void UseToken(ApiToken token)
    {
        Id = token.UserId;
        Scope = token.Scope;
        ApiTokenId = token.Id;
    }
}

internal sealed class FakeUnitOfWork : IUnitOfWork
{
    public int Saves { get; private set; }

    public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        Saves++;
        return Task.FromResult(0);
    }
}

/// <summary>Agent that reports a fixed set of containers and records the actions it was asked to run.</summary>
internal sealed class FakeAgentChannel : IAgentChannel
{
    public List<ContainerSnapshot> Containers { get; } = [];

    public List<string> Calls { get; } = [];

    public TimeSpan? LastStopTimeout { get; private set; }

    public bool Online { get; set; } = true;

    public StackBundle? LastBundle { get; private set; }

    /// <summary>Compose output the agent reports while deploying, restarting or taking down a stack.</summary>
    public List<string> DeployOutput { get; } = [];

    /// <summary>Thrown by a compose command (deploy, restart, down) after the output is reported.</summary>
    public Exception? DeployError { get; set; }

    public bool IsOnline(EnvironmentId environmentId) => Online;

    public AgentTerminalSupport TerminalSupport { get; set; } = AgentTerminalSupport.Full;

    public AgentTerminalSupport GetTerminalSupport(EnvironmentId environmentId) => Online ? TerminalSupport : AgentTerminalSupport.None;

    public List<EnvironmentId> Disconnected { get; } = [];

    public void Disconnect(EnvironmentId environmentId, string reason) => Disconnected.Add(environmentId);

    public Task<IReadOnlyList<ContainerSnapshot>> ListContainersAsync(EnvironmentId environmentId, CancellationToken cancellationToken)
    {
        Calls.Add("list");
        return Task.FromResult<IReadOnlyList<ContainerSnapshot>>(Containers.ToList());
    }

    public Task StartContainerAsync(EnvironmentId environmentId, string containerId, CancellationToken cancellationToken)
    {
        Calls.Add($"start {containerId}");
        return Task.CompletedTask;
    }

    public Task StopContainerAsync(
        EnvironmentId environmentId, string containerId, TimeSpan stopTimeout, CancellationToken cancellationToken)
    {
        Calls.Add($"stop {containerId}");
        LastStopTimeout = stopTimeout;
        return Task.CompletedTask;
    }

    public Task RestartContainerAsync(
        EnvironmentId environmentId, string containerId, TimeSpan stopTimeout, CancellationToken cancellationToken)
    {
        Calls.Add($"restart {containerId}");
        LastStopTimeout = stopTimeout;
        return Task.CompletedTask;
    }

    public Task DeployStackAsync(
        EnvironmentId environmentId, StackBundle bundle, Action<string> onProgress, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (!Online)
        {
            throw new AgentOfflineException(environmentId);
        }

        Calls.Add($"deploy {bundle.StackName}");
        LastBundle = bundle;
        DeployOutput.ForEach(onProgress);
        return DeployError is null ? Task.CompletedTask : Task.FromException(DeployError);
    }

    /// <summary>What <see cref="RenderStackAsync"/> answers; an agent too old to render when null.</summary>
    public RenderedCompose? Rendered { get; set; }

    public Task<RenderedCompose> RenderStackAsync(
        EnvironmentId environmentId, StackBundle bundle, Action<string> onProgress, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Calls.Add($"render {bundle.StackName}");
        return Rendered is { } rendered
            ? Task.FromResult(rendered)
            : Task.FromException<RenderedCompose>(new AgentCommandFailedException(environmentId, AgentErrorKind.Unsupported, "too old"));
    }

    public Task RestartStackAsync(
        EnvironmentId environmentId, StackName stackName, TimeSpan stopTimeout, Action<string> onProgress, CancellationToken cancellationToken) =>
        RunStackCommand($"restart-stack {stackName}", environmentId, stopTimeout, onProgress, cancellationToken);

    public Task DownStackAsync(
        EnvironmentId environmentId, StackName stackName, TimeSpan stopTimeout, Action<string> onProgress, CancellationToken cancellationToken) =>
        RunStackCommand($"down-stack {stackName}", environmentId, stopTimeout, onProgress, cancellationToken);

    public Task RemoveContainerAsync(EnvironmentId environmentId, string containerId, CancellationToken cancellationToken)
    {
        Calls.Add($"remove {containerId}");
        return Task.CompletedTask;
    }

    /// <summary>What <see cref="ListUnmanagedStacksAsync"/> answers.</summary>
    public List<UnmanagedStackSnapshot> UnmanagedStacks { get; } = [];

    /// <summary>The registry logins the last unmanaged stack command got.</summary>
    public IReadOnlyList<RegistryLogin>? LastRegistryLogins { get; private set; }

    public Task<IReadOnlyList<UnmanagedStackSnapshot>> ListUnmanagedStacksAsync(EnvironmentId environmentId, CancellationToken cancellationToken)
    {
        if (!Online)
        {
            throw new AgentOfflineException(environmentId);
        }

        Calls.Add("list-unmanaged");
        return Task.FromResult<IReadOnlyList<UnmanagedStackSnapshot>>(UnmanagedStacks.ToList());
    }

    public Task ControlUnmanagedStackAsync(
        EnvironmentId environmentId,
        StackName stackName,
        UnmanagedStackAction action,
        TimeSpan stopTimeout,
        IReadOnlyList<RegistryLogin> registryLogins,
        Action<string> onProgress,
        CancellationToken cancellationToken)
    {
        LastRegistryLogins = registryLogins;
        return RunStackCommand($"unmanaged-{action.ToString().ToLowerInvariant()} {stackName}", environmentId, stopTimeout, onProgress, cancellationToken);
    }

    /// <summary>Lines the agent returns for any container's log.</summary>
    public List<ContainerLogLine> LogLines { get; } = [];

    public ContainerLogQuery? LastLogQuery { get; private set; }

    public ContainerInspection? Inspection { get; set; }

    /// <summary>What <see cref="HashStackFilesAsync"/> returns, by stack name; a stack not listed was never deployed.</summary>
    public Dictionary<string, IReadOnlyList<HostStackFile>> HostFiles { get; } = [];

    public Task<IReadOnlyList<HostStackFile>?> HashStackFilesAsync(EnvironmentId environmentId, StackName stackName, CancellationToken cancellationToken)
    {
        Calls.Add($"hash {stackName}");
        return Task.FromResult(HostFiles.GetValueOrDefault(stackName.Value));
    }

    public Task<ContainerInspection> InspectContainerAsync(EnvironmentId environmentId, string containerId, CancellationToken cancellationToken)
    {
        Calls.Add($"inspect {containerId}");
        return Task.FromResult(Inspection ?? throw new NotFoundException("Container", containerId));
    }

    public Task<IReadOnlyList<ContainerLogLine>> ReadContainerLogsAsync(
        EnvironmentId environmentId, string containerId, ContainerLogQuery query, CancellationToken cancellationToken)
    {
        Calls.Add($"logs {containerId}");
        LastLogQuery = query;
        return Task.FromResult<IReadOnlyList<ContainerLogLine>>(LogLines.ToList());
    }

    public TerminalRequest? LastTerminal { get; private set; }

    public FakeTerminalSession Terminal { get; } = new();

    public Task<ITerminalSession> OpenTerminalAsync(
        EnvironmentId environmentId, string containerId, TerminalRequest request, CancellationToken cancellationToken)
    {
        Calls.Add($"terminal {containerId}");
        LastTerminal = request;
        return Task.FromResult<ITerminalSession>(Terminal);
    }

    /// <summary>Chunks a follow yields; it then ends, as when the container stops.</summary>
    public List<ContainerLogChunk> FollowChunks { get; } = [];

    public Task<IContainerLogFollow> FollowContainerLogsAsync(
        EnvironmentId environmentId, string containerId, ContainerLogQuery query, CancellationToken cancellationToken)
    {
        Calls.Add($"follow {containerId}");
        LastLogQuery = query;
        return Task.FromResult<IContainerLogFollow>(new FakeLogFollow(FollowChunks.ToList()));
    }

    private sealed class FakeLogFollow(List<ContainerLogChunk> chunks) : IContainerLogFollow
    {
        public async IAsyncEnumerable<ContainerLogChunk> ReadAllAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var chunk in chunks)
            {
                await Task.Yield();
                yield return chunk;
            }
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>Whether the last stack command got a token that can be cancelled.</summary>
    public bool? LastStackTokenCancellable { get; private set; }

    private Task RunStackCommand(
        string call, EnvironmentId environmentId, TimeSpan stopTimeout, Action<string> onProgress, CancellationToken cancellationToken)
    {
        if (!Online)
        {
            throw new AgentOfflineException(environmentId);
        }

        Calls.Add(call);
        LastStopTimeout = stopTimeout;
        LastStackTokenCancellable = cancellationToken.CanBeCanceled;
        DeployOutput.ForEach(onProgress);
        return DeployError is null ? Task.CompletedTask : Task.FromException(DeployError);
    }
}

internal sealed class InMemoryRegistryCredentials : InMemoryRepository<RegistryCredential, RegistryCredentialId>, IRegistryCredentialRepository
{
    public IReadOnlyList<RegistryCredential> All => Items;

    public Task<IReadOnlyList<RegistryCredential>> ListByEnvironmentAsync(EnvironmentId environmentId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<RegistryCredential>>(Items.Where(c => c.EnvironmentId == environmentId).OrderBy(c => c.Server).ToList());

    public Task<RegistryCredential?> FindByServerAsync(EnvironmentId environmentId, string server, CancellationToken cancellationToken) =>
        Task.FromResult(Items.FirstOrDefault(c => c.EnvironmentId == environmentId && c.Server == server));
}

/// <summary>"Encrypts" by adding a purpose prefix, so tests can see that a value was protected and for what.</summary>
internal sealed class FakeSecretProtector : ISecretProtector
{
    public string Protect(SecretPurpose purpose, string plaintext) => $"{purpose}:{plaintext}";

    public string Unprotect(SecretPurpose purpose, string protectedValue) =>
        protectedValue.StartsWith($"{purpose}:", StringComparison.Ordinal)
            ? protectedValue[(purpose.ToString().Length + 1)..]
            : throw new SecretUnreadableException(purpose, new InvalidOperationException("Not protected by this fake."));
}

internal sealed class InMemoryAgeKeys : InMemoryRepository<AgeKey, AgeKeyId>, IAgeKeyRepository
{
    public IReadOnlyList<AgeKey> All => Items;

    public Task<IReadOnlyList<AgeKey>> ListByEnvironmentAsync(EnvironmentId environmentId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AgeKey>>(Items
            .Where(k => k.EnvironmentId == environmentId)
            .OrderByDescending(k => k.CreatedAt)
            .ToList());

    public Task<IReadOnlyList<AgeKey>> FindByRecipientsAsync(IReadOnlyCollection<string> recipients, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AgeKey>>(Items.Where(k => recipients.Contains(k.Recipient)).ToList());

    public Task<IReadOnlyList<AgeKey>> ListAllAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AgeKey>>(Items.OrderByDescending(k => k.CreatedAt).ToList());
}

internal sealed class InMemoryRecoveryKeys : InMemoryRepository<RecoveryKey, RecoveryKeyId>, IRecoveryKeyRepository
{
    public IReadOnlyList<RecoveryKey> All => Items;

    public Task<IReadOnlyList<RecoveryKey>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<RecoveryKey>>(Items.OrderBy(k => k.IsRemoved).ThenBy(k => k.Name, StringComparer.Ordinal).ToList());

    public Task<RecoveryKey?> FindActiveByNameAsync(string name, CancellationToken cancellationToken) =>
        Task.FromResult(Items.SingleOrDefault(k => k.Name == name && !k.IsRemoved));

    public Task<RecoveryKey?> FindActiveByRecipientAsync(string recipient, CancellationToken cancellationToken) =>
        Task.FromResult(Items.SingleOrDefault(k => k.Recipient == recipient && !k.IsRemoved));
}

internal sealed class InMemoryReencryptionRecords : InMemoryRepository<ReencryptionRecord, ReencryptionRecordId>, IReencryptionRecordRepository
{
    public IReadOnlyList<ReencryptionRecord> All => Items;

    public Task<ReencryptionRecord?> FindByCommitAsync(RepositoryId repositoryId, CommitSha commit, CancellationToken cancellationToken) =>
        Task.FromResult(Items.SingleOrDefault(r => r.RepositoryId == repositoryId && r.Commit == commit));
}

/// <summary>Hands out <see cref="Keys"/> in order.</summary>
internal sealed class FakeAgeKeyGenerator : IAgeKeyGenerator
{
    public Queue<GeneratedAgeKey> Keys { get; } = new();

    public Task<GeneratedAgeKey> GenerateAsync(CancellationToken cancellationToken) => Task.FromResult(Keys.Dequeue());
}

/// <summary>"Decrypts" a file whose content is "encrypted for &lt;identity&gt;: &lt;plain text&gt;" when given that identity.</summary>
internal sealed class FakeSopsDecryptor : ISopsDecryptor
{
    public List<(StackFilePath Path, IReadOnlyList<string> Identities)> Calls { get; } = [];

    public Task<byte[]> DecryptAsync(
        StackFilePath path, byte[] content, IReadOnlyList<string> identities, CancellationToken cancellationToken, bool ignoreMac = false)
    {
        Calls.Add((path, identities));
        var text = System.Text.Encoding.UTF8.GetString(content);
        foreach (var identity in identities)
        {
            var prefix = $"encrypted for {identity}: ";
            var start = text.IndexOf(prefix, StringComparison.Ordinal);
            if (start >= 0)
            {
                var end = text.IndexOf('\n', start);
                return Task.FromResult(System.Text.Encoding.UTF8.GetBytes(text[(start + prefix.Length)..(end < 0 ? text.Length : end)]));
            }
        }

        throw new SopsDecryptionException("none of this environment's age keys is a recipient of the file.");
    }
}

/// <summary>Keeps what would go into the audit log, classifying outcomes as <see cref="AuditTrail"/> does.</summary>
internal sealed class FakeAuditTrail : IAuditTrail
{
    public List<(AuditAction Action, AuditOutcome Outcome, AuditTarget? Target, string? Details)> Entries { get; } = [];

    public async Task<T> RunAsync<T>(AuditDraft draft, Func<Task<T>> work, CancellationToken cancellationToken)
    {
        try
        {
            var result = await work();
            Entries.Add((draft.Action, draft.Failure is null ? AuditOutcome.Succeeded : AuditOutcome.Failed, draft.Target, Join(draft.Details, draft.Failure)));
            return result;
        }
        catch (Exception exception) when (exception is not UnauthenticatedException)
        {
            var (outcome, reason) = AuditOutcomes.Of(exception);
            Entries.Add((draft.Action, outcome, draft.Target, Join(draft.Details, reason)));
            throw;
        }
    }

    private static string? Join(string? details, string? reason) => details is null ? reason : reason is null ? details : $"{details}. {reason}";

    public Task RecordAsync(
        AuditAction action, AuditOutcome outcome, AuditTarget? target, string? details, CancellationToken cancellationToken, AuditPerson? actingAs = null)
    {
        Entries.Add((action, outcome, target, details));
        return Task.CompletedTask;
    }
}

internal sealed class InMemoryImageUpdateRecords
    : InMemoryRepository<ImageUpdateRecord, ImageUpdateRecordId>, IImageUpdateRecordRepository
{
    public Task<ImageUpdateRecord?> FindByCommitAsync(StackId stackId, CommitSha commit, CancellationToken cancellationToken) =>
        Task.FromResult(Items.SingleOrDefault(r => r.StackId == stackId && r.Commit == commit));

    /// <summary>The repositories of the stacks the records are for.</summary>
    public Dictionary<StackId, RepositoryId> Repositories { get; } = [];

    public Task<ImageUpdateRecord?> FindInRepositoryAsync(RepositoryId repositoryId, CommitSha commit, CancellationToken cancellationToken) =>
        Task.FromResult(Items.FirstOrDefault(r => r.Commit == commit && Repositories.TryGetValue(r.StackId, out var own) && own == repositoryId));

    public Task<IReadOnlyList<ImageUpdateRecord>> ListByStackAsync(StackId stackId, int limit, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ImageUpdateRecord>>(
            Items.Where(r => r.StackId == stackId).OrderByDescending(r => r.CreatedAt).Take(limit).ToList());
}

internal sealed class InMemorySecretEditRecords
    : InMemoryRepository<SecretEditRecord, SecretEditRecordId>, ISecretEditRecordRepository
{
    public Task<SecretEditRecord?> FindByCommitAsync(StackId stackId, CommitSha commit, CancellationToken cancellationToken) =>
        Task.FromResult(Items.SingleOrDefault(r => r.StackId == stackId && r.Commit == commit));
}

internal sealed class InMemoryFileEditRecords
    : InMemoryRepository<FileEditRecord, FileEditRecordId>, IFileEditRecordRepository
{
    public Task<FileEditRecord?> FindByCommitAsync(StackId stackId, CommitSha commit, CancellationToken cancellationToken) =>
        Task.FromResult(Items.SingleOrDefault(r => r.StackId == stackId && r.Commit == commit));
}

/// <summary>
/// Applies image changes as plain text replacements, one per change: enough to check the endorsement of update commits
/// without YAML, which the infrastructure tests cover.
/// </summary>
internal sealed class TextImageRewriter : IComposeImageRewriter
{
    public IReadOnlyList<ComposeImageSlot> Find(string yaml, ImagePolicy policy) =>
        throw new NotSupportedException();

    public ComposeRewrite Rewrite(string yaml, ImagePolicy policy, string value) =>
        throw new NotSupportedException();

    public string? Apply(string yaml, IReadOnlyList<ImageChange> changes)
    {
        foreach (var change in changes)
        {
            var at = yaml.IndexOf("image: " + change.From + "\n", StringComparison.Ordinal);
            if (at < 0)
            {
                return null;
            }

            yaml = yaml[..at] + "image: " + change.To + "\n" + yaml[(at + 7 + change.From.Length + 1)..];
        }

        return yaml;
    }
}

internal sealed class InMemoryImagePolicies : InMemoryRepository<ImagePolicy, ImagePolicyId>, IImagePolicyRepository
{
    public Task<IReadOnlyList<ImagePolicy>> ListByStackAsync(StackId stackId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ImagePolicy>>(Items.Where(p => p.StackId == stackId).OrderBy(p => p.Image.Value, StringComparer.Ordinal).ToList());

    public Task<IReadOnlyList<ImagePolicy>> ListPolledAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ImagePolicy>>(Items.Where(p => p.Poll && !p.IsPinned).ToList());
}

internal sealed class FakeTerminalSession : ITerminalSession
{
    public bool Tty { get; set; } = true;

    public bool Disposed { get; private set; }

    public async IAsyncEnumerable<TerminalEvent> ReadAllAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        yield break;
    }

    public Task SendInputAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task ResizeAsync(int cols, int rows, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task CloseInputAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

/// <summary>A .sops.yaml reader with one rule for every file; versions are "the same except recipients" when equal.</summary>
internal sealed class FakeSopsConfigReader : ISopsConfigReader
{
    public SopsEncryptionRule RuleFor(string config, StackFilePath path) => new(["age1"]);

    public IReadOnlyList<SopsConfigRule> ReadRules(string config) => [];

    public int? RuleIndexFor(string config, string path) => null;

    public string WithRecipients(string config, IReadOnlyDictionary<int, IReadOnlyList<string>> recipients) => config;

    public bool SameExceptRecipients(string before, string after) => before == after;
}
