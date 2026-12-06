using System.Text;
using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Application.Deployments;
using ContainerForest.Aggregator.Application.Deployments.Steps;
using ContainerForest.Aggregator.Application.Secrets;
using ContainerForest.Aggregator.Domain.Deployments;
using ContainerForest.Aggregator.Domain.Environments;
using static ContainerForest.Aggregator.Application.Tests.Deployments.DeployFixtures;

namespace ContainerForest.Aggregator.Application.Tests.Deployments;

public class SopsDecryptStepTests
{
    private const string OldRecipient = "age1dhw2uyj0rk688e62zmaz2xfaf2jn46ckkdey5ut7d8avperufqwq83nxng";
    private const string NewRecipient = "age1qyqszqgpqyqszqgpqyqszqgpqyqszqgpqyqszqgpqyqszqgpqyqs3290gq";

    private readonly InMemoryAgeKeys keys = new();
    private readonly InMemoryRecoveryKeys recoveryKeys = new();
    private readonly FakeSecretProtector protector = new();
    private readonly FakeSopsDecryptor sops = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Files_without_sops_metadata_pass_through_without_keys()
    {
        var context = Fetched("compose.yaml", File("compose.yaml", "services: {}"), File("README.md", "uses sops: see docs"));

        await Step().ExecuteAsync(context, Ct);

        Assert.Empty(sops.Calls);
        Assert.All(context.Source.Files, f => Assert.False(f.IsSecret));
    }

    [Fact]
    public async Task Encrypted_files_are_decrypted_with_all_keys_of_the_environment_and_marked_secret()
    {
        var context = Fetched("compose.yaml", File("compose.yaml", "services: {}"), Encrypted(".env", "old-identity", "TOKEN=s3cret"));
        AddKey(context.Environment, OldRecipient, "old-identity", Now.AddDays(-1));
        AddKey(context.Environment, NewRecipient, "new-identity", Now);

        await Step().ExecuteAsync(context, Ct);

        var (path, identities) = Assert.Single(sops.Calls);
        Assert.Equal(".env", path.Value);
        Assert.Equal(["new-identity", "old-identity"], identities);
        var secret = Assert.Single(context.Source.Files, f => f.IsSecret);
        Assert.Equal("TOKEN=s3cret", Encoding.UTF8.GetString(secret.Content));
        Assert.False(context.Source.Files.Single(f => f.Path.Value == "compose.yaml").IsSecret);
    }

    [Fact]
    public async Task Log_names_the_files_but_never_their_content()
    {
        var context = Fetched("compose.yaml", File("compose.yaml", "services: {}"), Encrypted("secrets/db.yaml", "identity", "password: hunter2"));
        AddKey(context.Environment, OldRecipient, "identity", Now);

        await Step().ExecuteAsync(context, Ct);

        var line = Assert.Single(Lines(context, DeploymentLogLevel.Info));
        Assert.Contains("secrets/db.yaml", line, StringComparison.Ordinal);
        Assert.DoesNotContain(context.Deployment.Log, l => l.Text.Contains("hunter2", StringComparison.Ordinal)
            || l.Text.Contains("identity:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Environment_without_a_key_fails_with_what_to_do()
    {
        var context = Fetched("compose.yaml", Encrypted(".env", "identity", "TOKEN=x"));

        var error = await Assert.ThrowsAsync<DeploymentFailedException>(() => Step().ExecuteAsync(context, Ct));

        Assert.Contains("has no age key", error.Message, StringComparison.Ordinal);
        Assert.Contains(".env", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Keys_of_other_environments_are_not_used()
    {
        var context = Fetched("compose.yaml", Encrypted(".env", "other-identity", "TOKEN=x"));
        AddKey(context.Environment, OldRecipient, "identity", Now);
        var other = DockerEnvironment.Create("other", isPrivate: false, Now);
        AddKey(other, NewRecipient, "other-identity", Now);

        var error = await Assert.ThrowsAsync<DeploymentFailedException>(() => Step().ExecuteAsync(context, Ct));

        Assert.StartsWith("Could not decrypt '.env': none of this environment's age keys", error.Message, StringComparison.Ordinal);
        Assert.Equal(["identity"], Assert.Single(sops.Calls).Identities);
    }

    [Fact]
    public async Task Unreadable_private_key_fails_the_deployment()
    {
        var context = Fetched("compose.yaml", Encrypted(".env", "identity", "TOKEN=x"));
        keys.Add(AgeKey.Create(context.Environment.Id, OldRecipient, "protected with a lost key ring", Now));

        var error = await Assert.ThrowsAsync<DeploymentFailedException>(() => Step().ExecuteAsync(context, Ct));

        Assert.Contains(OldRecipient, error.Message, StringComparison.Ordinal);
        Assert.Empty(sops.Calls);
    }

    [Fact]
    public async Task Plain_file_under_the_forest_filter_fails_the_deployment()
    {
        var context = Fetched(
            "apps/web/compose.yaml",
            File("compose.yaml", "services: {}"),
            File(".gitattributes", "local.env filter=forest\n"),
            File("local.env", "TOKEN=hunter2"),
            Encrypted(".env", "identity", "TOKEN=x"));
        context.Source = context.Source with { OuterAttributes = [new GitAttributesFile("", ".env filter=forest\n")] };
        AddKey(context.Environment, OldRecipient, "identity", Now);

        var error = await Assert.ThrowsAsync<DeploymentFailedException>(() => Step().ExecuteAsync(context, Ct));

        Assert.Contains("(local.env)", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", error.Message, StringComparison.Ordinal);
        Assert.Empty(sops.Calls);
    }

    [Fact]
    public async Task Encrypted_files_under_the_forest_filter_deploy()
    {
        var context = Fetched("compose.yaml", File(".gitattributes", "*.env filter=forest\n"), Encrypted(".env", "identity", "TOKEN=x"));
        AddKey(context.Environment, OldRecipient, "identity", Now);

        await Step().ExecuteAsync(context, Ct);

        Assert.Single(context.Source.Files, f => f.IsSecret);
    }

    [Fact]
    public async Task Stack_decrypts_with_the_environments_keys_and_its_own_but_not_another_stacks()
    {
        const string OtherRecipient = "age1lggyhqrw2nlhcxprm67z43rta597azn8gknawjehu9d9dl0jq3yqqvfafg";
        var context = Fetched("compose.yaml", Encrypted(".env", "own-identity", "TOKEN=x"));
        AddKey(context.Environment, OldRecipient, "shared-identity", Now);
        keys.Add(AgeKey.Create(context.Environment.Id, NewRecipient, protector.Protect(SecretPurpose.AgeIdentity, "own-identity"), Now, context.Stack.Id));
        keys.Add(AgeKey.Create(context.Environment.Id, OtherRecipient, protector.Protect(SecretPurpose.AgeIdentity, "other-identity"), Now, Domain.Common.StackId.New()));

        await Step().ExecuteAsync(context, Ct);

        Assert.Equal(["own-identity", "shared-identity"], Assert.Single(sops.Calls).Identities.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_key_nobody_registered_is_a_warning_naming_the_file()
    {
        const string Stranger = "age1lggyhqrw2nlhcxprm67z43rta597azn8gknawjehu9d9dl0jq3yqqvfafg";
        var context = Fetched("compose.yaml", File("compose.yaml", "services: {}"), EncryptedFor(".env", "identity", OldRecipient, Stranger));
        AddKey(context.Environment, OldRecipient, "identity", Now);

        await Step().ExecuteAsync(context, Ct);

        var warning = Assert.Single(Lines(context, DeploymentLogLevel.Warning));
        Assert.Contains(".env", warning, StringComparison.Ordinal);
        Assert.Contains($"unregistered key {Stranger}", warning, StringComparison.Ordinal);
        Assert.Single(sops.Calls);
    }

    [Fact]
    public async Task Under_enforce_a_key_nobody_registered_refuses_before_decrypting()
    {
        const string Stranger = "age1lggyhqrw2nlhcxprm67z43rta597azn8gknawjehu9d9dl0jq3yqqvfafg";
        var context = Fetched(Domain.Policies.ComposePolicyMode.Enforce, "compose.yaml", File("compose.yaml", "services: {}"), EncryptedFor(".env", "identity", OldRecipient, Stranger));
        AddKey(context.Environment, OldRecipient, "identity", Now);

        var error = await Assert.ThrowsAsync<DeploymentFailedException>(() => Step().ExecuteAsync(context, Ct));

        Assert.Contains("forest recovery-key add", error.Message, StringComparison.Ordinal);
        Assert.Empty(sops.Calls);
    }

    [Fact]
    public async Task Recovery_keys_are_registered_only_for_their_environments_and_while_in_use()
    {
        const string Backup = "age1lggyhqrw2nlhcxprm67z43rta597azn8gknawjehu9d9dl0jq3yqqvfafg";
        var context = Fetched(Domain.Policies.ComposePolicyMode.Enforce, "compose.yaml", File("compose.yaml", "services: {}"), EncryptedFor(".env", "identity", OldRecipient, Backup));
        AddKey(context.Environment, OldRecipient, "identity", Now);
        var key = Domain.Secrets.RecoveryKey.Create("backup", Backup, null, null, Domain.Common.UserId.New(), "admin", Now);
        recoveryKeys.Add(key);

        await Step().ExecuteAsync(context, Ct);
        Assert.Empty(Lines(context, DeploymentLogLevel.Warning));

        key.Remove(Domain.Common.UserId.New(), "admin", Now);
        var again = Fetched(Domain.Policies.ComposePolicyMode.Audit, "compose.yaml", File("compose.yaml", "services: {}"), EncryptedFor(".env", "identity", OldRecipient, Backup));
        keys.Add(AgeKey.Create(again.Environment.Id, NewRecipient, protector.Protect(SecretPurpose.AgeIdentity, "identity"), Now));
        await Step().ExecuteAsync(again, Ct);

        Assert.Contains("removed recovery key 'backup'", Assert.Single(Lines(again, DeploymentLogLevel.Warning)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_registered_recovery_key_the_file_lacks_is_a_note()
    {
        var context = Fetched("compose.yaml", File("compose.yaml", "services: {}"), EncryptedFor(".env", "identity", OldRecipient));
        AddKey(context.Environment, OldRecipient, "identity", Now);
        recoveryKeys.Add(Domain.Secrets.RecoveryKey.Create(
            "backup", "age1lggyhqrw2nlhcxprm67z43rta597azn8gknawjehu9d9dl0jq3yqqvfafg", context.Environment.Id, null, Domain.Common.UserId.New(), "admin", Now));

        await Step().ExecuteAsync(context, Ct);

        Assert.Empty(Lines(context, DeploymentLogLevel.Warning));
        Assert.Contains(Lines(context, DeploymentLogLevel.Info), l => l.Contains("not yet re-encrypted for recovery key(s) backup", StringComparison.Ordinal));
    }

    // Dotenv metadata with the age recipients, as sops writes them.
    private static SourceFile EncryptedFor(string path, string identity, params string[] recipients) =>
        File(path, $"encrypted for {identity}: TOKEN=x\n" + string.Concat(recipients.Select((r, i) => $"sops_age__list_{i}__map_recipient={r}\n")) + "sops_version=3.13.3\n");

    private SopsDecryptStep Step() => new(keys, recoveryKeys, new InMemoryEnvironments(), new InMemoryStacks(), protector, sops);

    private void AddKey(DockerEnvironment environment, string recipient, string identity, DateTimeOffset createdAt) =>
        keys.Add(AgeKey.Create(environment.Id, recipient, protector.Protect(SecretPurpose.AgeIdentity, identity), createdAt));

    // Dotenv metadata makes the file count as SOPS-encrypted; the fake decryptor reads the rest.
    private static SourceFile Encrypted(string path, string identity, string plainText) => path.EndsWith(".yaml", StringComparison.Ordinal)
        ? File(path, $"data: encrypted for {identity}: {plainText}\nsops:\n    version: 3.13.3\n")
        : File(path, $"encrypted for {identity}: {plainText}\nsops_version=3.13.3\n");
}
