using ContainerForest.Aggregator.Application.Environments;
using ContainerForest.Aggregator.Application.Stacks;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Environments;
using ContainerForest.Aggregator.Domain.Secrets;

namespace ContainerForest.Aggregator.Application.Secrets;

/// <summary>Whose key a recipient of a sops file is (ADR-0024 point 2).</summary>
public enum RecipientKind
{
    /// <summary>A key of an environment, held by the aggregator.</summary>
    Environment,

    /// <summary>A key of one stack (ADR-0012), held by the aggregator.</summary>
    Stack,

    /// <summary>A registered recovery key that applies to the environment in question.</summary>
    Recovery,

    /// <summary>A registered recovery key, but of another environment: not registered for this one.</summary>
    RecoveryOfOtherEnvironment,

    /// <summary>A recovery key that was registered and has been removed.</summary>
    RemovedRecovery,

    /// <summary>A key nobody registered.</summary>
    Unknown,
}

/// <param name="Name">"R2", "R2/app" or the recovery key's name; null for an unknown key.</param>
/// <param name="EnvironmentName">For a recovery key of one environment, which.</param>
public sealed record ClassifiedRecipient(string Recipient, RecipientKind Kind, string? Name, string? EnvironmentName = null)
{
    /// <summary>The aggregator's own keys and recovery keys that apply are registered; anything else is not.</summary>
    public bool IsRegistered => Kind is RecipientKind.Environment or RecipientKind.Stack or RecipientKind.Recovery;

    /// <summary>For a deployment log or the CLI: "recovery key offline (of environment L1)", "age1abc…".</summary>
    public string Describe() => Kind switch
    {
        RecipientKind.Environment => $"the key of environment {Name}",
        RecipientKind.Stack => $"the key of stack {Name}",
        RecipientKind.Recovery => $"recovery key '{Name}'",
        RecipientKind.RecoveryOfOtherEnvironment => $"recovery key '{Name}' of environment {EnvironmentName}",
        RecipientKind.RemovedRecovery => $"removed recovery key '{Name}'",
        _ => $"unregistered key {Recipient}",
    };
}

/// <summary>
/// Every key the aggregator knows, at one moment: its own age keys with their owners' names, and the registered
/// recovery keys, removed ones included. Loaded once per operation, then asked many times.
/// </summary>
public sealed class SecretKeyDirectory
{
    private readonly Dictionary<string, (AgeKey Key, string Owner)> own = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RecoveryKey> recovery = new(StringComparer.Ordinal);
    private readonly Dictionary<EnvironmentId, string> environmentNames = [];

    private SecretKeyDirectory()
    {
    }

    /// <summary>The registered recovery keys in use.</summary>
    public IReadOnlyList<RecoveryKey> ActiveRecoveryKeys => recovery.Values.Where(k => !k.IsRemoved).OrderBy(k => k.Name, StringComparer.Ordinal).ToList();

    public static async Task<SecretKeyDirectory> LoadAsync(
        IAgeKeyRepository ageKeys,
        IRecoveryKeyRepository recoveryKeys,
        IEnvironmentRepository environments,
        IStackRepository stacks,
        CancellationToken cancellationToken)
    {
        var directory = new SecretKeyDirectory();
        var stackNames = new Dictionary<StackId, string>();
        foreach (var environment in await environments.ListAsync(cancellationToken))
        {
            directory.environmentNames[environment.Id] = environment.Name.ToString();
            foreach (var stack in await stacks.ListByEnvironmentAsync(environment.Id, cancellationToken))
            {
                stackNames[stack.Id] = stack.Name.Value;
            }
        }

        foreach (var key in await ageKeys.ListAllAsync(cancellationToken))
        {
            var environment = directory.environmentNames.GetValueOrDefault(key.EnvironmentId, "?");
            var owner = key.StackId is { } stackId ? $"{environment}/{stackNames.GetValueOrDefault(stackId, "?")}" : environment;
            directory.own.TryAdd(key.Recipient, (key, owner));
        }

        // A recipient registered again after a removal is the one in use; otherwise the newest removal names it.
        foreach (var key in (await recoveryKeys.ListAsync(cancellationToken)).OrderBy(k => !k.IsRemoved).ThenByDescending(k => k.RemovedAt))
        {
            directory.recovery.TryAdd(key.Recipient, key);
        }

        return directory;
    }

    /// <summary>The aggregator's own key with this recipient, and its owner ("R2" or "R2/app").</summary>
    public (AgeKey Key, string Owner)? OwnKey(string recipient) => own.TryGetValue(recipient, out var found) ? found : null;

    public string EnvironmentName(EnvironmentId id) => environmentNames.GetValueOrDefault(id, id.ToString());

    /// <param name="environment">The environment the file is for; null to only name the key.</param>
    public ClassifiedRecipient Classify(string recipient, EnvironmentId? environment)
    {
        if (own.TryGetValue(recipient, out var mine))
        {
            return new ClassifiedRecipient(recipient, mine.Key.StackId is null ? RecipientKind.Environment : RecipientKind.Stack, mine.Owner);
        }

        if (!recovery.TryGetValue(recipient, out var key))
        {
            return new ClassifiedRecipient(recipient, RecipientKind.Unknown, null);
        }

        var scope = key.EnvironmentId is { } id ? EnvironmentName(id) : null;
        if (key.IsRemoved)
        {
            return new ClassifiedRecipient(recipient, RecipientKind.RemovedRecovery, key.Name, scope);
        }

        return environment is null || key.AppliesTo(environment.Value)
            ? new ClassifiedRecipient(recipient, RecipientKind.Recovery, key.Name, scope)
            : new ClassifiedRecipient(recipient, RecipientKind.RecoveryOfOtherEnvironment, key.Name, scope);
    }

    /// <summary>The recovery keys in use that apply to any of the environments.</summary>
    public IReadOnlyList<RecoveryKey> RecoveryKeysFor(IEnumerable<EnvironmentId> environments)
    {
        var set = environments.ToHashSet();
        return ActiveRecoveryKeys.Where(k => k.EnvironmentId is null || set.Contains(k.EnvironmentId.Value)).ToList();
    }

    /// <summary>The newest key of the same owner as <paramref name="key"/>: the one rules should name (ADR-0021 point 6.2).</summary>
    public AgeKey NewestOfOwner(AgeKey key) =>
        own.Values.Select(v => v.Key)
            .Where(k => k.EnvironmentId == key.EnvironmentId && k.StackId == key.StackId)
            .MaxBy(k => (k.CreatedAt, k.Id.Value)) ?? key;
}
