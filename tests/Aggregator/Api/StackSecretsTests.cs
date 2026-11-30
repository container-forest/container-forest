using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ContainerForest.Aggregator.Application.Deployments;
using ContainerForest.Aggregator.Application.Images;
using ContainerForest.Aggregator.Domain.Repositories;
using ContainerForest.Aggregator.Domain.Stacks;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ContainerForest.Aggregator.Api.Tests;

/// <summary>A stack's secrets in the panel (ADR-0020) through the API, with sops, git reads and git writes stubbed.</summary>
public class StackSecretsTests
{
    private const string Head = "0123456789abcdef0123456789abcdef01234567";
    private const string Path = "l1/app.env";
    private const string Compose = "services:\n  web:\n    image: nginx:1.27\n    env_file: app.env\n";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task List_names_the_keys_and_reveal_needs_a_fresh_confirmation()
    {
        var (app, _) = Create();
        await using var __ = app;
        await using var agent = await app.EnrollAndConnectAsync();
        var stack = await SetUpAsync(app, agent, "TOKEN=s3cret\nMODE=prod\n");
        var client = app.CreateClient();

        var list = await client.GetFromJsonAsync<ListView>($"/api/stacks/{stack}/secrets", AggregatorApp.Json, Ct);
        var file = Assert.Single(list!.Files);
        Assert.Equal((Path, "dotenv", true, false), (file.Path, file.Format, file.Decryptable, file.PartiallyEncrypted));
        Assert.Equal(("Environment", "test"), (file.Recipients.Single().Kind, file.Recipients.Single().Name));
        Assert.True(list.CanReveal && list.CanEdit);

        await HttpAssert.StatusAsync(HttpStatusCode.Forbidden, client.PostAsJsonAsync($"/api/stacks/{stack}/secrets/reveal", new { path = Path }, Ct));
        var response = await client.PostAsJsonAsync(
            $"/api/stacks/{stack}/secrets/reveal", new { path = Path, confirmation = await ConfirmAsync(client) }, Ct);

        await HttpAssert.StatusAsync(HttpStatusCode.OK, response);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var revealed = (await response.Content.ReadFromJsonAsync<RevealView>(AggregatorApp.Json, Ct))!;
        var plain = Encoding.UTF8.GetString(revealed.Content);
        Assert.Equal("TOKEN=s3cret\nMODE=prod", plain);
        Assert.Equal(["s3cret", "prod"], revealed.EncryptedValues.Select(v => plain.Substring(v.Start, v.Length)));
        Assert.Equal((Head, false), (revealed.Commit, revealed.Unverified));
        var audit = await client.GetStringAsync("/api/audit?category=Secrets", Ct);
        Assert.Contains("SecretRevealed", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret", audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Viewer_sees_the_list_but_reveals_nothing_and_a_token_needs_the_secrets_flag()
    {
        var (app, _) = Create();
        await using var __ = app;
        await using var agent = await app.EnrollAndConnectAsync();
        var stack = await SetUpAsync(app, agent, "TOKEN=s3cret\n");
        var client = app.CreateClient();
        var bob = await app.CreateUserAsync("bob", isAdmin: false);
        await HttpAssert.StatusAsync(HttpStatusCode.Created, client.PostAsJsonAsync(
            $"/api/users/{bob}/role-assignments", new { environmentId = agent.EnvironmentId, stackId = (Guid?)null, role = "Viewer" }, Ct));
        var viewer = app.CreateClientAs("bob");

        var list = await viewer.GetFromJsonAsync<ListView>($"/api/stacks/{stack}/secrets", AggregatorApp.Json, Ct);
        Assert.False(list!.CanReveal);
        Assert.False(list.CanEdit);
        var denied = await viewer.PostAsJsonAsync(
            $"/api/stacks/{stack}/secrets/reveal", new { path = Path, confirmation = await ConfirmAsync(viewer, AggregatorApp.DefaultPassword) }, Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Forbidden, denied);

        var plainToken = await TokenAsync(client, secrets: false);
        await HttpAssert.StatusAsync(HttpStatusCode.Forbidden, WithToken(app, plainToken).PostAsJsonAsync($"/api/stacks/{stack}/secrets/reveal", new { path = Path }, Ct));
        var secretsToken = WithToken(app, await TokenAsync(client, secrets: true));
        await HttpAssert.StatusAsync(HttpStatusCode.OK, secretsToken.PostAsJsonAsync($"/api/stacks/{stack}/secrets/reveal", new { path = Path }, Ct));
        var edit = Edit("TOKEN=other\n", confirmation: null);
        await HttpAssert.StatusAsync(HttpStatusCode.Forbidden, secretsToken.PutAsJsonAsync($"/api/stacks/{stack}/secrets", edit, Ct));
        await HttpAssert.StatusAsync(HttpStatusCode.BadRequest, client.PostAsJsonAsync(
            $"/api/stacks/{stack}/secrets/reveal", new { path = "other/app.env", confirmation = await ConfirmAsync(client) }, Ct));
    }

    [Fact]
    public async Task Edit_commits_for_the_editor_and_deploys_exactly_that_commit()
    {
        var (app, writer) = Create();
        await using var __ = app;
        await using var agent = await app.EnrollAndConnectAsync();
        var stack = await SetUpAsync(app, agent, "TOKEN=s3cret\n");
        var client = app.CreateClient();
        var confirmation = await ConfirmAsync(client);

        var preview = await EditAsync(client, stack, Edit("TOKEN=n3w\n", confirmation, dryRun: true));
        Assert.False(preview.Committed);
        Assert.Equal(preview.RecipientsBefore, preview.RecipientsAfter);
        Assert.Empty(writer.Commits);

        var result = await EditAsync(client, stack, Edit("TOKEN=n3w\n", confirmation, message: "rotate the token"));

        Assert.True(result.Committed);
        var commit = Assert.Single(writer.Commits);
        Assert.Equal((result.Commit, "admin", "container-forest"), (commit.Sha, commit.Author, commit.Committer));
        Assert.StartsWith("rotate the token\n\nForest-Secret-Edit: ", commit.Message, StringComparison.Ordinal);
        Assert.Equal(result.Commit, Assert.Single(writer.Pushed));

        var command = await agent.ReceiveAsync();
        Assert.Equal(result.Commit, command.DeployStack.CommitSha);
        Assert.Equal("TOKEN=n3w", command.DeployStack.Files.Single(f => f.Path == "app.env").Content.ToStringUtf8());
        await command.RespondAsync(agent);
        var deployment = await client.GetFromJsonAsync<DeploymentView>($"/api/deployments/{result.DeploymentId}", AggregatorApp.Json, Ct);
        Assert.Equal("SecretEdit", deployment!.Trigger);
        var audit = await client.GetStringAsync("/api/audit?category=Secrets", Ct);
        Assert.Contains("SecretEdited", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("n3w", audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Edit_needs_a_confirmation_and_the_file_as_the_editor_saw_it()
    {
        var (app, writer) = Create();
        await using var __ = app;
        await using var agent = await app.EnrollAndConnectAsync();
        var stack = await SetUpAsync(app, agent, "TOKEN=s3cret\n");
        var client = app.CreateClient();
        const string older = "1111111111111111111111111111111111111111";
        app.Commits.Files[(older, Path)] = "TOKEN=ENC[old]\nsops_version=3.13.3\n"u8.ToArray();

        await HttpAssert.StatusAsync(HttpStatusCode.Forbidden, client.PutAsJsonAsync($"/api/stacks/{stack}/secrets", Edit("TOKEN=x\n", null), Ct));
        var changed = await client.PutAsJsonAsync($"/api/stacks/{stack}/secrets", Edit("TOKEN=x\n", await ConfirmAsync(client), baseCommit: older), Ct);

        await HttpAssert.StatusAsync(HttpStatusCode.Conflict, changed);
        Assert.Contains("changed since you opened it", await changed.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Empty(writer.Commits);
    }

    [Fact]
    public async Task Values_the_rule_would_leave_plain_need_consent()
    {
        var (app, writer) = Create();
        await using var __ = app;
        await using var agent = await app.EnrollAndConnectAsync();
        var stack = await SetUpAsync(app, agent, "TOKEN=s3cret\nMODE=prod\n");
        var client = app.CreateClient();
        var recipient = (await client.GetFromJsonAsync<ListView>($"/api/stacks/{stack}/secrets", AggregatorApp.Json, Ct))!.Files.Single().Recipients.Single().Recipient;
        app.Commits.Files[(Head, ".sops.yaml")] = Encoding.UTF8.GetBytes($"creation_rules:\n  - age: {recipient}\n    unencrypted_regex: ^MODE$\n");
        var confirmation = await ConfirmAsync(client);

        var preview = await EditAsync(client, stack, Edit("TOKEN=s3cret\nMODE=dev\n", confirmation, dryRun: true));
        Assert.Equal(["MODE"], preview.BecomingPlain);
        Assert.Equal(["TOKEN"], preview.EncryptedValues.Select(v => v.Path));
        Assert.Equal("s3cret", "TOKEN=s3cret\nMODE=dev\n".Substring(preview.EncryptedValues[0].Start, preview.EncryptedValues[0].Length));
        var refused = await client.PutAsJsonAsync($"/api/stacks/{stack}/secrets", Edit("TOKEN=s3cret\nMODE=dev\n", confirmation), Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Conflict, refused);
        Assert.Contains("plain text in git: MODE", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Empty(writer.Commits);

        var accepted = await EditAsync(client, stack, Edit("TOKEN=s3cret\nMODE=dev\n", confirmation, allowPlainValues: true));
        Assert.True(accepted.Committed);
        await (await agent.ReceiveAsync()).RespondAsync(agent);
    }

    [Fact]
    public async Task File_changed_outside_sops_is_revealed_only_unverified_and_fixed_by_saving_it()
    {
        var (app, writer) = Create();
        await using var __ = app;
        await using var agent = await app.EnrollAndConnectAsync();
        var stack = await SetUpAsync(app, agent, "TOKEN=s3cret\n", tamper: true);
        var client = app.CreateClient();
        var confirmation = await ConfirmAsync(client);

        var plain = await client.PostAsJsonAsync($"/api/stacks/{stack}/secrets/reveal", new { path = Path, confirmation }, Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.UnprocessableEntity, plain);
        Assert.Contains("changed outside sops", await plain.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        var unverified = await client.PostAsJsonAsync($"/api/stacks/{stack}/secrets/reveal", new { path = Path, confirmation, ignoreMac = true }, Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.OK, unverified);
        Assert.True((await unverified.Content.ReadFromJsonAsync<RevealView>(AggregatorApp.Json, Ct))!.Unverified);

        await HttpAssert.StatusAsync(HttpStatusCode.Conflict, client.PutAsJsonAsync($"/api/stacks/{stack}/secrets", Edit("TOKEN=s3cret\n", confirmation), Ct));
        var fixedUp = await EditAsync(client, stack, Edit("TOKEN=s3cret\n", confirmation, ignoreMac: true));
        Assert.True(fixedUp.Committed);
        await (await agent.ReceiveAsync()).RespondAsync(agent);
        Assert.DoesNotContain("sops_stub_tampered", writer.Commits.Single().Content, StringComparison.Ordinal);
        var audit = await client.GetStringAsync("/api/audit?category=Secrets", Ct);
        Assert.Contains("SecretRevealedUnverified", audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task On_a_signed_only_stack_the_edit_goes_only_on_endorsed_content_and_endorses_its_commit()
    {
        var (app, writer) = Create();
        await using var __ = app;
        await using var agent = await app.EnrollAndConnectAsync();
        var stack = await SetUpAsync(app, agent, "TOKEN=s3cret\n");
        var client = app.CreateClient();
        await HttpAssert.StatusAsync(HttpStatusCode.OK, client.PutAsJsonAsync($"/api/stacks/{stack}/require-signed-commits", new { enabled = true }, Ct));
        var confirmation = await ConfirmAsync(client);

        var unendorsed = await client.PutAsJsonAsync($"/api/stacks/{stack}/secrets", Edit("TOKEN=n3w\n", confirmation), Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Conflict, unendorsed);
        Assert.Contains("not endorsed", await unendorsed.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        await HttpAssert.StatusAsync(HttpStatusCode.Accepted, client.PostAsJsonAsync(
            $"/api/stacks/{stack}/deployments", new { pull = false, approveCommit = Head }, Ct));
        await (await agent.ReceiveAsync()).RespondAsync(agent);
        await WaitUntilDeployedAsync(client, stack);
        var result = await EditAsync(client, stack, Edit("TOKEN=n3w\n", confirmation));
        var command = await agent.ReceiveAsync();
        Assert.Equal(result.Commit, command.DeployStack.CommitSha);
        await command.RespondAsync(agent);

        var deployment = await client.GetFromJsonAsync<JsonElement>($"/api/deployments/{result.DeploymentId}", AggregatorApp.Json, Ct);
        Assert.Equal("SecretEdit", deployment.GetProperty("endorsement").GetProperty("status").GetString());
        Assert.Single(writer.Commits);
    }

    [Fact]
    public async Task Held_stack_refuses_edits_until_the_hold_is_released()
    {
        var (app, writer) = Create();
        await using var __ = app;
        await using var agent = await app.EnrollAndConnectAsync();
        var stack = await SetUpAsync(app, agent, "TOKEN=s3cret\n");
        var client = app.CreateClient();
        await HttpAssert.StatusAsync(HttpStatusCode.Accepted, client.PostAsJsonAsync($"/api/stacks/{stack}/deployments", new { pull = false }, Ct));
        await (await agent.ReceiveAsync()).RespondAsync(agent);
        await WaitUntilDeployedAsync(client, stack);
        await HttpAssert.StatusAsync(HttpStatusCode.Accepted, client.PostAsJsonAsync($"/api/stacks/{stack}/rollback", new { commit = Head }, Ct));
        await (await agent.ReceiveAsync()).RespondAsync(agent);
        await WaitUntilHeldAsync(client, stack);

        var list = await client.GetFromJsonAsync<JsonElement>($"/api/stacks/{stack}/secrets", AggregatorApp.Json, Ct);
        Assert.False(list.GetProperty("canEdit").GetBoolean());
        Assert.Contains("held", list.GetProperty("editUnavailable").GetString(), StringComparison.Ordinal);
        var refused = await client.PutAsJsonAsync($"/api/stacks/{stack}/secrets", Edit("TOKEN=n3w\n", await ConfirmAsync(client)), Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Conflict, refused);
        Assert.Empty(writer.Commits);
    }

    private static async Task WaitUntilHeldAsync(HttpClient client, Guid stackId)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var view = await client.GetFromJsonAsync<JsonElement>($"/api/stacks/{stackId}", AggregatorApp.Json, Ct);
            if (view.GetProperty("heldCommit").ValueKind == JsonValueKind.String)
            {
                return;
            }

            await Task.Delay(50, Ct);
        }

        Assert.Fail("The stack is not held.");
    }

    private static async Task WaitUntilDeployedAsync(HttpClient client, Guid stackId)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var view = await client.GetFromJsonAsync<JsonElement>($"/api/stacks/{stackId}", AggregatorApp.Json, Ct);
            if (view.GetProperty("deployedCommit").ValueKind == JsonValueKind.String)
            {
                return;
            }

            await Task.Delay(50, Ct);
        }

        Assert.Fail("The stack was not deployed.");
    }

    private static (AggregatorApp App, StubSecretWriter Writer) Create()
    {
        StubSecretWriter? writer = null;
        var app = new AggregatorApp
        {
            Customize = builder => builder.ConfigureTestServices(services =>
            {
                services.Replace(ServiceDescriptor.Singleton<ICommitSigner>(new StubSigner()));
                services.Replace(ServiceDescriptor.Singleton<ISshKeyGenerator>(new StubKeys()));
                services.Replace(ServiceDescriptor.Singleton<IGitWriter>(sp => writer!));
            }),
        };
        writer = new StubSecretWriter(app);
        return (app, writer);
    }

    /// <summary>A stack "app" in l1/ with an environment key, its .env encrypted for it, and a push token on the connection.</summary>
    private static async Task<Guid> SetUpAsync(AggregatorApp app, FakeAgent agent, string plain, bool tamper = false)
    {
        var client = app.CreateClient();
        var connection = await client.PostAsJsonAsync(
            "/api/git-connections",
            new { name = "team", urlPrefix = "https://gitea.example.com/team/", accessToken = new { token = "gitea_read" }, allEnvironments = true },
            Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Created, connection);
        var connectionId = (await connection.Content.ReadFromJsonAsync<IdView>(AggregatorApp.Json, Ct))!.Id;
        await HttpAssert.StatusAsync(
            HttpStatusCode.OK,
            client.PutAsJsonAsync($"/api/git-connections/{connectionId}/push-credential", new { userName = "forest-bot", token = "gitea_push_secret" }, Ct));
        var repository = await client.PostAsJsonAsync(
            "/api/repositories", new { name = "app-deploy", url = "https://gitea.example.com/team/app-deploy.git", connectionId }, Ct);
        var repositoryId = (await repository.Content.ReadFromJsonAsync<IdView>(AggregatorApp.Json, Ct))!.Id;

        var key = await client.PostAsync($"/api/environments/{agent.EnvironmentId}/age-keys", null, Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Created, key);
        var recipient = (await key.Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct)).GetProperty("recipient").GetString()!;
        var config = $"creation_rules:\n  - age: {recipient}\n";
        var encrypted = await client.PostAsJsonAsync(
            "/api/sops/encrypt", new { path = Path, sopsConfig = config, content = Encoding.UTF8.GetBytes(plain) }, Ct);
        var cipher = Encoding.UTF8.GetString((await encrypted.Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct)).GetProperty("content").GetBytesFromBase64());
        if (tamper)
        {
            cipher += "sops_stub_tampered=1\n";
        }

        app.Commits.Files[(Head, Path)] = Encoding.UTF8.GetBytes(cipher);
        app.Commits.Files[(Head, ".sops.yaml")] = Encoding.UTF8.GetBytes(config);
        app.Git.Snapshot = new GitSnapshot(CommitSha.Parse(Head), [File("compose.yaml", Compose), File("app.env", cipher)], []);

        var created = await client.PostAsJsonAsync(
            $"/api/environments/{agent.EnvironmentId}/stacks", new { name = "app", repositoryId, branch = "main", composePath = "l1/compose.yaml" }, Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Created, created);
        return (await created.Content.ReadFromJsonAsync<IdView>(AggregatorApp.Json, Ct))!.Id;
    }

    private static object Edit(
        string content, string? confirmation, bool dryRun = false, string? message = null, string baseCommit = Head,
        bool allowPlainValues = false, bool ignoreMac = false) =>
        new { path = Path, baseCommit, content = Encoding.UTF8.GetBytes(content), message, allowPlainValues, ignoreMac, dryRun, confirmation };

    private static async Task<EditView> EditAsync(HttpClient client, Guid stackId, object edit)
    {
        var response = await client.PutAsJsonAsync($"/api/stacks/{stackId}/secrets", edit, Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.OK, response);
        return (await response.Content.ReadFromJsonAsync<EditView>(AggregatorApp.Json, Ct))!;
    }

    private static async Task<string> ConfirmAsync(HttpClient client, string password = AggregatorApp.AdminPassword)
    {
        var response = await client.PostAsJsonAsync("/api/auth/confirm/password", new { password }, Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.OK, response);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct)).GetProperty("token").GetString()!;
    }

    private static async Task<string> TokenAsync(HttpClient client, bool secrets)
    {
        var response = await client.PostAsJsonAsync("/api/me/tokens", new { name = secrets ? "git" : "ci", readOnly = false, secrets }, Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Created, response);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct)).GetProperty("token").GetString()!;
    }

    private static HttpClient WithToken(AggregatorApp app, string token)
    {
        var client = app.CreateClientAs(null);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static SourceFile File(string path, string content) =>
        new(StackFilePath.Parse(path), Encoding.UTF8.GetBytes(content), IsExecutable: false);

    private sealed record IdView(Guid Id);

    private sealed record RecipientView(string Recipient, string Kind, string? Name);

    private sealed record FileView(string Path, string Format, RecipientView[] Recipients, bool Decryptable, bool PartiallyEncrypted);

    private sealed record ListView(FileView[] Files, bool CanReveal, bool CanEdit);

    private sealed record RangeView(string Path, int Start, int Length);

    private sealed record RevealView(string Commit, byte[] Content, RangeView[] EncryptedValues, bool Unverified);

    private sealed record EditView(bool Committed, string? Commit, Guid? DeploymentId, string[] RecipientsBefore, string[] RecipientsAfter, string[] BecomingPlain, string[] NewPlain, RangeView[] EncryptedValues);

    private sealed record DeploymentView(string Trigger, string Status);

    private sealed class StubSigner : ICommitSigner
    {
        public Task<string> SignAsync(string privateKey, byte[] data, CancellationToken cancellationToken) =>
            Task.FromResult("-----BEGIN SSH SIGNATURE-----\nstub\n-----END SSH SIGNATURE-----\n");
    }

    private sealed class StubKeys : ISshKeyGenerator
    {
        public Task<GeneratedSshKey> GenerateAsync(string comment, CancellationToken cancellationToken) =>
            Task.FromResult(new GeneratedSshKey(
                "-----BEGIN OPENSSH PRIVATE KEY-----stub",
                "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAINX3MltKY5wuuud0d6OKbOIYmZfhVtfR7HGKjMX7b8BU container-forest"));
    }

    /// <summary>
    /// Makes commits without git: each gets a new SHA with the parent's files and the new one, the stub inspector knows
    /// its diff and files, and after the push the stub git source serves it as the branch head.
    /// </summary>
    private sealed class StubSecretWriter(AggregatorApp app) : IGitWriter
    {
        public ConcurrentQueue<(string Sha, string Content, string Message, string Author, string Committer)> Commits { get; } = new();

        public List<string> Pushed { get; } = [];

        public Task<CommitSha> CreateCommitAsync(
            GitRepository repository, GitFileCommit commit, Func<byte[], Task<string>> sign, CancellationToken cancellationToken)
        {
            var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(Guid.NewGuid().ToByteArray()));
            foreach (var ((parent, path), content) in app.Commits.Files.Where(f => f.Key.Commit == commit.Parent.Value).ToList())
            {
                app.Commits.Files[(sha, path)] = content;
            }

            var before = app.Commits.Files[(commit.Parent.Value, commit.Path)];
            app.Commits.Files[(sha, commit.Path)] = commit.Content;
            app.Commits.Diffs[sha] = new CommitDiff(commit.Parent, [commit.Path], before, commit.Content);
            Commits.Enqueue((sha, Encoding.UTF8.GetString(commit.Content), commit.Message, commit.AuthorName, commit.CommitterName ?? commit.AuthorName));
            return Task.FromResult(CommitSha.Parse(sha));
        }

        public Task PushAsync(GitRepository repository, GitAccess access, CommitSha commit, BranchName branch, CancellationToken cancellationToken)
        {
            Assert.Equal("gitea_push_secret", access.Credentials!.Token);
            Pushed.Add(commit.Value);
            var content = app.Commits.Files[(commit.Value, Path)];
            app.Git.Snapshot = new GitSnapshot(
                commit, [File("compose.yaml", Compose), new SourceFile(StackFilePath.Parse("app.env"), content, IsExecutable: false)], []);
            return Task.CompletedTask;
        }
    }
}
