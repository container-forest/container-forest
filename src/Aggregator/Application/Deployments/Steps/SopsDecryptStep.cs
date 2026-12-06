using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Application.Secrets;
using ContainerForest.Aggregator.Domain.Environments;
using ContainerForest.Aggregator.Domain.Stacks;

namespace ContainerForest.Aggregator.Application.Deployments.Steps;

/// <summary>
/// Decrypts the stack's SOPS files with the age keys of the target environment and of the stack itself only, so a file
/// encrypted for another environment, or for another stack's own key, fails here instead of reaching this host. Decrypted files are marked secret: the agent keeps them in
/// memory (tmpfs). The log names the files, never their content.
/// </summary>
/// <remarks>
/// Before decrypting, every recipient of every file is checked against the registered keys (ADR-0024 point 3): a key
/// nobody registered for this environment is a warning, and refuses the deployment under an Enforce compose policy.
/// A file that .gitattributes puts under the forest git filter but that is not encrypted was committed in plain text
/// from a clone without the filter (ADR-0010). The deployment fails: deploying it would hide the leak, and the secret
/// is in the repository's history either way.
/// </remarks>
public sealed class SopsDecryptStep(
    IAgeKeyRepository keys,
    IRecoveryKeyRepository recoveryKeys,
    Environments.IEnvironmentRepository environments,
    Stacks.IStackRepository stacks,
    ISecretProtector protector,
    ISopsDecryptor sops) : IDeployStep
{
    public string Name => "Decrypt SOPS files";

    public async Task ExecuteAsync(DeployContext context, CancellationToken cancellationToken)
    {
        var source = context.Source;
        var encrypted = source.Files.Where(f => SopsFile.IsEncrypted(f.Path, f.Content)).ToList();
        EnsureFilteredFilesEncrypted(context, encrypted);
        if (encrypted.Count == 0)
        {
            context.Info("No SOPS-encrypted files.");
            return;
        }

        var environment = context.Environment;
        // The environment's keys and this stack's own (ADR-0012): another stack's ciphertext copied here stays closed.
        var environmentKeys = (await keys.ListByEnvironmentAsync(environment.Id, cancellationToken))
            .Where(k => k.Serves(context.Stack))
            .ToList();
        if (environmentKeys.Count == 0)
        {
            throw new DeploymentFailedException(
                $"{Describe(encrypted)} encrypted with SOPS, but environment '{environment.Name}' has no age key. " +
                "An administrator creates one on the environment's keys page; then add its public key to .sops.yaml " +
                "and re-encrypt the files (sops updatekeys).");
        }

        await CheckRecipientsAsync(context, encrypted, cancellationToken);
        var identities = environmentKeys.Select(Unprotect).ToList();
        context.DecryptionIdentities = identities;
        var decrypted = new Dictionary<StackFilePath, byte[]>();
        foreach (var file in encrypted)
        {
            try
            {
                decrypted[file.Path] = await sops.DecryptAsync(file.Path, file.Content, identities, cancellationToken);
            }
            catch (SopsDecryptionException ex)
            {
                throw new DeploymentFailedException($"Could not decrypt '{file.Path}': {ex.Message}");
            }
        }

        context.Source = source with
        {
            Files = source.Files
                .Select(f => decrypted.TryGetValue(f.Path, out var content) ? f with { Content = content, IsSecret = true } : f)
                .ToList(),
        };
        context.Info(
            $"Decrypted {Describe(encrypted)} with the {environmentKeys.Count} age key(s) of environment '{environment.Name}' and the stack; " +
            "the agent keeps them in memory only.");
    }

    private static void EnsureFilteredFilesEncrypted(DeployContext context, List<SourceFile> encrypted)
    {
        var directory = context.Stack.ComposePath.Directory;
        string InRepository(string path) => directory.Length == 0 ? path : $"{directory}/{path}";

        var source = context.Source;
        var attributes = new GitAttributes((source.OuterAttributes ?? []).Concat(source.Files
            .Where(f => f.Path.FileName == GitAttributes.FileName)
            .Select(f => new GitAttributesFile(InRepository(f.Path.Directory).TrimEnd('/'), System.Text.Encoding.UTF8.GetString(f.Content)))));
        var plain = source.Files
            .Where(f => !encrypted.Contains(f) && attributes.IsFiltered(InRepository(f.Path.Value)))
            .Select(f => f.Path.Value)
            .ToList();
        if (plain.Count > 0)
        {
            throw new DeploymentFailedException(
                $"{plain.Count} file(s) marked filter=forest in .gitattributes are not encrypted ({string.Join(", ", plain)}): " +
                "they were committed in plain text from a clone without the forest git filter. Treat the secrets as leaked: " +
                "change them, then run 'forest git setup' in the clone and commit the files again.");
        }
    }

    /// <summary>
    /// Names each recipient that is not registered for this environment (ADR-0024 points 2 and 3), and the registered
    /// recovery keys a file lacks. Under Enforce an unregistered recipient refuses the deployment, before decryption.
    /// </summary>
    private async Task CheckRecipientsAsync(DeployContext context, List<SourceFile> encrypted, CancellationToken cancellationToken)
    {
        var directory = await SecretKeyDirectory.LoadAsync(keys, recoveryKeys, environments, stacks, cancellationToken);
        var environment = context.Environment.Id;
        var unregistered = new List<string>();
        foreach (var file in encrypted)
        {
            var recipients = SopsFile.AgeRecipients(file.Content).Select(r => directory.Classify(r, environment)).ToList();
            var problems = recipients.Where(r => !r.IsRegistered).Select(r => r.Describe())
                .Concat(SopsFile.OtherMasterKeys(file.Path, file.Content).Select(t => $"a {t} key, which cannot be registered"))
                .ToList();
            if (problems.Count > 0)
            {
                var line = $"'{file.Path}' is encrypted for {string.Join(", ", problems)}: whoever holds it can read the file without the aggregator.";
                unregistered.Add(line);
                context.Warn(line);
            }

            // Only the keys a file serves the aggregator with show it was meant for this environment; others are not ours to judge.
            if (recipients.Any(r => r.Kind is RecipientKind.Environment or RecipientKind.Stack))
            {
                var missing = directory.RecoveryKeysFor([environment]).Where(k => !recipients.Any(r => r.Recipient == k.Recipient)).ToList();
                if (missing.Count > 0)
                {
                    context.Info(
                        $"'{file.Path}' is not yet re-encrypted for recovery key(s) {string.Join(", ", missing.Select(k => k.Name))} " +
                        "('forest secrets sync' in a clone, or re-encrypt the repositories from the panel).");
                }
            }
        }

        if (unregistered.Count > 0 && context.Policy.Mode == Domain.Policies.ComposePolicyMode.Enforce)
        {
            throw new DeploymentFailedException(
                $"Environment '{context.Environment.Name}' enforces its policy, and {unregistered.Count} file(s) are encrypted for keys nobody " +
                "registered for it. An administrator registers the key as a recovery key ('forest recovery-key add'), or the key is " +
                "removed from .sops.yaml and the files re-encrypted ('forest secrets access set <dir> --drop-unregistered', then 'forest secrets sync').");
        }
    }

    private static string Describe(List<SourceFile> files) =>
        $"{files.Count} file(s) ({string.Join(", ", files.Select(f => f.Path.Value))})";

    private string Unprotect(AgeKey key)
    {
        try
        {
            return protector.Unprotect(SecretPurpose.AgeIdentity, key.ProtectedIdentity);
        }
        catch (SecretUnreadableException)
        {
            throw new DeploymentFailedException(
                $"The private part of age key {key.Recipient} cannot be decrypted (the aggregator's key ring was lost or changed). " +
                "Create a new key, re-encrypt the files for it and delete this one.");
        }
    }
}
