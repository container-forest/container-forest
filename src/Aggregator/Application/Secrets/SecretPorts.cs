using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Environments;
using ContainerForest.Aggregator.Domain.Secrets;
using ContainerForest.Aggregator.Domain.Stacks;

namespace ContainerForest.Aggregator.Application.Secrets;

public interface IAgeKeyRepository : IRepository<AgeKey, AgeKeyId>
{
    /// <summary>Newest first: the first key is the one to encrypt new files for.</summary>
    Task<IReadOnlyList<AgeKey>> ListByEnvironmentAsync(EnvironmentId environmentId, CancellationToken cancellationToken);

    /// <summary>Every key of every environment, newest first.</summary>
    Task<IReadOnlyList<AgeKey>> ListAllAsync(CancellationToken cancellationToken);

    /// <summary>The keys, of any environment, whose public keys are among <paramref name="recipients"/>.</summary>
    Task<IReadOnlyList<AgeKey>> FindByRecipientsAsync(IReadOnlyCollection<string> recipients, CancellationToken cancellationToken);
}

public interface ISecretEditRecordRepository : IRepository<SecretEditRecord, SecretEditRecordId>
{
    Task<SecretEditRecord?> FindByCommitAsync(StackId stackId, CommitSha commit, CancellationToken cancellationToken);
}

/// <summary>Registered recovery keys (ADR-0024), removed ones included.</summary>
public interface IRecoveryKeyRepository : IRepository<RecoveryKey, RecoveryKeyId>
{
    /// <summary>Every key, those in use first, by name.</summary>
    Task<IReadOnlyList<RecoveryKey>> ListAsync(CancellationToken cancellationToken);

    Task<RecoveryKey?> FindActiveByNameAsync(string name, CancellationToken cancellationToken);

    Task<RecoveryKey?> FindActiveByRecipientAsync(string recipient, CancellationToken cancellationToken);
}

public interface IReencryptionRecordRepository : IRepository<ReencryptionRecord, ReencryptionRecordId>
{
    Task<ReencryptionRecord?> FindByCommitAsync(RepositoryId repositoryId, CommitSha commit, CancellationToken cancellationToken);
}

/// <summary>Creates age key pairs. Implemented with the age-keygen binary in the infrastructure layer.</summary>
public interface IAgeKeyGenerator
{
    Task<GeneratedAgeKey> GenerateAsync(CancellationToken cancellationToken);
}

/// <param name="Recipient">The public key, "age1…".</param>
/// <param name="Identity">The private key, "AGE-SECRET-KEY-1…"; it is encrypted before it is stored.</param>
public sealed record GeneratedAgeKey(string Recipient, string Identity)
{
    // Records print every property; the private key must not reach a log through ToString.
    public override string ToString() => $"{nameof(GeneratedAgeKey)} {{ Recipient = {Recipient} }}";
}

/// <summary>Decrypts SOPS files. Implemented with the sops binary in the infrastructure layer.</summary>
public interface ISopsDecryptor
{
    /// <param name="path">Where the file lies in the stack; its extension tells the format, as for sops itself.</param>
    /// <param name="identities">The environment's private keys; any of them may be a recipient of the file.</param>
    /// <param name="ignoreMac">
    /// Decrypt even when the file's MAC does not match (sops --ignore-mac): only for a person recovering a file someone
    /// changed outside sops (ADR-0020, item 3a), never for a deployment.
    /// </param>
    /// <exception cref="SopsDecryptionException">The file cannot be decrypted with these keys or is damaged.</exception>
    Task<byte[]> DecryptAsync(
        StackFilePath path, byte[] content, IReadOnlyList<string> identities, CancellationToken cancellationToken, bool ignoreMac = false);
}

/// <summary>Why a file could not be decrypted, readable by the user; it never contains the file's content.</summary>
/// <param name="macMismatch">The keys decrypted the file, but its MAC does not match: it was changed outside sops.</param>
public sealed class SopsDecryptionException(string message, bool macMismatch = false) : Exception(message)
{
    public bool MacMismatch { get; } = macMismatch;
}

/// <summary>Encrypts SOPS files for age recipients. Implemented with the sops binary in the infrastructure layer.</summary>
public interface ISopsEncryptor
{
    /// <param name="path">Where the file lies in the repository; its extension tells the format, as for sops itself.</param>
    /// <exception cref="SopsEncryptionException">sops could not encrypt the content, e.g. it is not valid YAML.</exception>
    Task<byte[]> EncryptAsync(StackFilePath path, byte[] content, SopsEncryptionRule rule, CancellationToken cancellationToken);
}

/// <summary>Changes the recipients of an encrypted SOPS file (ADR-0024). Implemented with the sops binary.</summary>
public interface ISopsReencryptor
{
    /// <param name="identities">Private keys, one of which is a recipient of the file.</param>
    /// <param name="recipients">Exactly the age recipients the file is encrypted for afterwards.</param>
    /// <param name="newDataKey">Encrypt the values with a new data key, as when a recipient is removed.</param>
    /// <exception cref="SopsDecryptionException">The keys are not recipients of the file, or sops failed.</exception>
    Task<byte[]> ReencryptAsync(
        StackFilePath path,
        byte[] ciphertext,
        IReadOnlyList<string> identities,
        IReadOnlyList<string> recipients,
        bool newDataKey,
        CancellationToken cancellationToken);
}

/// <summary>Reads a repository's <c>.sops.yaml</c>. Implemented with YamlDotNet in the infrastructure layer.</summary>
public interface ISopsConfigReader
{
    /// <summary>The first creation rule whose <c>path_regex</c> matches the path, as sops chooses it.</summary>
    /// <exception cref="SopsConfigException">The file is not valid, no rule matches, or the rule needs more than age.</exception>
    SopsEncryptionRule RuleFor(string config, StackFilePath path);

    /// <summary>The creation rules, in order (ADR-0024).</summary>
    /// <exception cref="SopsConfigException">The file is not valid or has no creation rules.</exception>
    IReadOnlyList<SopsConfigRule> ReadRules(string config);

    /// <summary>The index of the rule sops would take for the path; null when none matches.</summary>
    /// <exception cref="SopsConfigException">The file is not valid, or a path_regex is not supported.</exception>
    int? RuleIndexFor(string config, string path);

    /// <summary>
    /// The file with the age value of each given rule replaced by these recipients; everything else, comments included,
    /// stays as it is.
    /// </summary>
    /// <exception cref="SopsConfigException">A rule's age value is not a scalar on its own (a list or a block scalar).</exception>
    string WithRecipients(string config, IReadOnlyDictionary<int, IReadOnlyList<string>> recipients);

    /// <summary>Whether two versions of the file differ in nothing but the rules' age recipients; false when either is not valid.</summary>
    bool SameExceptRecipients(string before, string after);
}

/// <param name="PathRegex">Null for a rule that takes every file.</param>
/// <param name="HasOtherKeys">The rule names keys other than age (pgp, kms, key_groups, …).</param>
public sealed record SopsConfigRule(int Index, string? PathRegex, IReadOnlyList<string> AgeRecipients, bool HasOtherKeys);

/// <summary>
/// The part of a <c>.sops.yaml</c> creation rule the aggregator encrypts with: age recipients only, and which values
/// to encrypt. Other key types (KMS, Vault, PGP) would make the aggregator call out to services named by the
/// repository, so a rule that needs them is refused; such files are encrypted with local sops.
/// </summary>
public sealed record SopsEncryptionRule(
    IReadOnlyList<string> AgeRecipients,
    string? EncryptedRegex = null,
    string? UnencryptedRegex = null,
    string? EncryptedSuffix = null,
    string? UnencryptedSuffix = null,
    string? EncryptedCommentRegex = null,
    string? UnencryptedCommentRegex = null,
    bool MacOnlyEncrypted = false);

/// <summary>Why a <c>.sops.yaml</c> cannot be used, readable by the user.</summary>
public sealed class SopsConfigException(string message) : Exception(message);

/// <summary>Why a file could not be encrypted, readable by the user; it never contains the file's content.</summary>
public sealed class SopsEncryptionException(string message) : Exception(message);

/// <summary>
/// What a sops file encrypts, value by value (ADR-0020, item 3a): a file may encrypt only some values, and the rest is
/// plain text in git. Implemented with YamlDotNet in the infrastructure layer.
/// </summary>
public interface ISopsValueReader
{
    /// <summary>The values of an encrypted file and which of them are encrypted; empty for a binary file.</summary>
    /// <exception cref="SopsDecryptionException">The file cannot be read in its format.</exception>
    SopsValues Read(StackFilePath path, byte[] ciphertext);

    /// <summary>
    /// Where the values at <paramref name="paths"/> are in the decrypted file, so the panel can mask them; values it
    /// cannot find are left out.
    /// </summary>
    IReadOnlyList<SopsValueRange> Locate(StackFilePath path, byte[] plaintext, IReadOnlyCollection<string> paths);
}

/// <param name="Paths">Every value of the file, as paths like "db.password", "hosts[0]" or "TOKEN", in file order; the sops metadata is not among them.</param>
/// <param name="Encrypted">The paths whose values are encrypted in git.</param>
/// <param name="Selectors">The selectors of the file's own metadata that encrypted only some values ("encrypted_regex: ^password$"); empty when all are.</param>
/// <param name="MacOnlyEncrypted">The MAC covers only the encrypted values: the plain ones can be changed without breaking the file.</param>
public sealed record SopsValues(
    IReadOnlyList<string> Paths, IReadOnlySet<string> Encrypted, IReadOnlyList<string> Selectors, bool MacOnlyEncrypted)
{
    public static readonly SopsValues None = new([], new HashSet<string>(), [], false);

    public bool IsPartial => Paths.Any(p => !Encrypted.Contains(p));

    // Records print every property; paths are not secret, but keep log lines short.
    public override string ToString() => $"{nameof(SopsValues)} {{ {Encrypted.Count} of {Paths.Count} encrypted }}";
}

/// <summary>A value in a decrypted file, in UTF-16 characters from its start.</summary>
public sealed record SopsValueRange(string Path, int Start, int Length);
