using System.Text.RegularExpressions;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Environments;

namespace ContainerForest.Aggregator.Domain.Secrets;

/// <summary>
/// An age recipient registered by name (ADR-0024) that may read the SOPS files of every environment, or of one, besides
/// the aggregator's own keys: a backup key kept offline, or a person's key for plain sops. The aggregator stores only the
/// public recipient; the private part stays with whoever holds it.
/// </summary>
/// <remarks>
/// Removing a key keeps the row with <see cref="RemovedAt"/>: deployments, the CLI and re-encryption then name it as a
/// removed key and drop it from rules, instead of treating it as a stranger's. A removed key still decrypts every file
/// in git it was a recipient of; only new secret values close it out.
/// </remarks>
public sealed partial class RecoveryKey : Entity<RecoveryKeyId>
{
    public const int MaxNameLength = 64;

    public const int MaxDescriptionLength = 500;

    private RecoveryKey(
        RecoveryKeyId id,
        string name,
        string recipient,
        EnvironmentId? environmentId,
        string? description,
        UserId createdBy,
        string createdByName,
        DateTimeOffset createdAt)
        : base(id)
    {
        Name = name;
        Recipient = recipient;
        EnvironmentId = environmentId;
        Description = description;
        CreatedBy = createdBy;
        CreatedByName = createdByName;
        CreatedAt = createdAt;
    }

    // For EF Core.
    private RecoveryKey()
    {
        Name = null!;
        Recipient = null!;
        CreatedByName = null!;
    }

    /// <summary>"offline-backup": lowercase letters, digits, '.', '_' and '-'.</summary>
    public string Name { get; private init; }

    /// <summary>The public key, "age1…".</summary>
    public string Recipient { get; private init; }

    /// <summary>The one environment the key may read; null for every environment.</summary>
    public EnvironmentId? EnvironmentId { get; private init; }

    /// <summary>Where it is kept, who holds it.</summary>
    public string? Description { get; private init; }

    public UserId CreatedBy { get; private init; }

    public string CreatedByName { get; private init; }

    public DateTimeOffset CreatedAt { get; private init; }

    public UserId? RemovedBy { get; private set; }

    public string? RemovedByName { get; private set; }

    public DateTimeOffset? RemovedAt { get; private set; }

    public bool IsRemoved => RemovedAt is not null;

    /// <summary>Whether a file deployed to <paramref name="environment"/> may be encrypted for this key.</summary>
    public bool AppliesTo(EnvironmentId environment) => !IsRemoved && (EnvironmentId is null || EnvironmentId == environment);

    /// <exception cref="DomainValidationException">A name or recipient that is not valid, or a description that is too long.</exception>
    public static RecoveryKey Create(
        string name,
        string recipient,
        EnvironmentId? environmentId,
        string? description,
        UserId createdBy,
        string createdByName,
        DateTimeOffset now)
    {
        name = name.Trim();
        if (!NamePattern().IsMatch(name) || name.Length > MaxNameLength)
        {
            throw new DomainValidationException(
                $"'{name}' is not a key name: up to {MaxNameLength} lowercase letters, digits, '.', '_' and '-', starting with a letter or digit.");
        }

        description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (description?.Length > MaxDescriptionLength)
        {
            throw new DomainValidationException($"The description must be at most {MaxDescriptionLength} characters.");
        }

        return new RecoveryKey(
            RecoveryKeyId.New(), name, AgeKey.NormalizeRecipient(recipient.Trim()), environmentId, description, createdBy,
            createdByName.Length > 128 ? createdByName[..128] : createdByName, now);
    }

    /// <exception cref="DomainConflictException">The key is removed already.</exception>
    public void Remove(UserId by, string byName, DateTimeOffset now)
    {
        if (IsRemoved)
        {
            throw new DomainConflictException($"Recovery key '{Name}' is removed already.");
        }

        RemovedBy = by;
        RemovedByName = byName.Length > 128 ? byName[..128] : byName;
        RemovedAt = now;
    }

    [GeneratedRegex(@"^[a-z0-9][a-z0-9._-]*\z")]
    private static partial Regex NamePattern();
}
