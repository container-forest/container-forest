using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ContainerForest.Aggregator.Application.Deployments;
using ContainerForest.Aggregator.Application.Images;
using ContainerForest.Aggregator.Application.Secrets;
using ContainerForest.Aggregator.Domain.Repositories;
using ContainerForest.Aggregator.Domain.Stacks;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ContainerForest.Aggregator.Api.Tests;

/// <summary>Recovery keys and re-encrypting repositories (ADR-0024) through the API, with git writes and sops stubbed.</summary>
public class RecoveryKeyTests
{
    private const string Head = "0123456789abcdef0123456789abcdef01234567";
    private const string Backup = "age1lggyhqrw2nlhcxprm67z43rta597azn8gknawjehu9d9dl0jq3yqqvfafg";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_session_registers_a_key_only_with_a_fresh_confirmation_and_removing_keeps_it_named()
    {
        await using var app = new AggregatorApp();
        var session = app.CreateClient();

        var unconfirmed = await session.PostAsJsonAsync("/api/recovery-keys", new { name = "backup", recipient = Backup }, Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Forbidden, unconfirmed);

        var tokens = await TokenClientAsync(app);
        var secretKey = await tokens.PostAsJsonAsync("/api/recovery-keys", new { name = "backup", recipient = "AGE-SECRET-KEY-1QQQQ" }, Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.BadRequest, secretKey);
        var registered = await tokens.PostAsJsonAsync("/api/recovery-keys", new { name = "backup", recipient = Backup, description = "in the safe" }, Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Created, registered);
        var again = await tokens.PostAsJsonAsync("/api/recovery-keys", new { name = "other", recipient = Backup }, Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Conflict, again);

        var id = (await registered.Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct)).GetProperty("id").GetGuid();
        await HttpAssert.StatusAsync(HttpStatusCode.NoContent, tokens.PostAsJsonAsync($"/api/recovery-keys/{id}/remove", new { }, Ct));

        var key = Assert.Single((await session.GetFromJsonAsync<JsonElement[]>("/api/recovery-keys", AggregatorApp.Json, Ct))!);
        Assert.Equal("backup", key.GetProperty("name").GetString());
        Assert.NotEqual(JsonValueKind.Null, key.GetProperty("removedAt").ValueKind);
        var audit = await session.GetStringAsync("/api/audit?category=Secrets", Ct);
        Assert.Contains("RecoveryKeyRegistered", audit, StringComparison.Ordinal);
        Assert.Contains("RecoveryKeyRemoved", audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reencryption_adds_the_registered_key_to_the_rule_and_the_files_in_one_recorded_commit()
    {
        var writer = new StubFilesWriter();
        await using var app = new AggregatorApp
        {
            Customize = builder => builder.ConfigureTestServices(services =>
            {
                services.Replace(ServiceDescriptor.Singleton<ICommitSigner>(new StubSigner()));
                services.Replace(ServiceDescriptor.Singleton<ISshKeyGenerator>(new StubKey()));
                services.Replace(ServiceDescriptor.Singleton<IGitWriter>(writer));
            }),
        };
        writer.App = app;
        await using var agent = await app.EnrollAndConnectAsync();
        var client = app.CreateClient();
        var key = await client.PostAsync($"/api/environments/{agent.EnvironmentId}/age-keys", null, Ct);
        var recipient = (await key.Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct)).GetProperty("recipient").GetString()!;
        var repositoryId = await SetUpRepositoryAsync(app, agent.EnvironmentId);
        var config = $"creation_rules:\n  # environment prod\n  - path_regex: ^l1/\n    age: {recipient}\n";
        var secret = await app.Sops.EncryptAsync(StackFilePath.Parse("l1/app.env"), "TOKEN=s3cret\n"u8.ToArray(), new SopsEncryptionRule([recipient]), Ct);
        app.Commits.Files[(Head, ".sops.yaml")] = Encoding.UTF8.GetBytes(config);
        app.Commits.Files[(Head, "l1/app.env")] = secret;
        app.Commits.Files[(Head, "l1/compose.yaml")] = "services: {}\n"u8.ToArray();
        var tokens = await TokenClientAsync(app);
        await HttpAssert.StatusAsync(HttpStatusCode.Created, tokens.PostAsJsonAsync("/api/recovery-keys", new { name = "backup", recipient = Backup }, Ct));

        var plan = await (await client.PostAsJsonAsync("/api/reencryptions", new { dryRun = true }, Ct)).Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct);

        var branch = Assert.Single(plan.GetProperty("branches").EnumerateArray());
        Assert.Equal("Planned", branch.GetProperty("status").GetString());
        Assert.Equal(["recovery key backup"], branch.GetProperty("rules")[0].GetProperty("added").EnumerateArray().Select(a => a.GetString()));
        var file = Assert.Single(branch.GetProperty("files").EnumerateArray());
        Assert.Equal(("l1/app.env", false), (file.GetProperty("path").GetString(), file.GetProperty("newDataKey").GetBoolean()));
        Assert.Empty(writer.Commits);

        var run = await client.PostAsJsonAsync(
            "/api/reencryptions",
            new { dryRun = false, expectedHeads = new Dictionary<string, string> { [branch.GetProperty("key").GetString()!] = Head } },
            Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.OK, run);
        var result = Assert.Single((await run.Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct)).GetProperty("branches").EnumerateArray());

        Assert.Equal("Committed", result.GetProperty("status").GetString());
        Assert.False(result.GetProperty("headMoved").GetBoolean());
        var commit = Assert.Single(writer.Commits);
        Assert.Equal(result.GetProperty("commit").GetString(), commit.Sha);
        Assert.Contains("Forest-Reencrypt: true", commit.Message, StringComparison.Ordinal);
        Assert.Contains("Forest-Reencryption: ", commit.Message, StringComparison.Ordinal);
        Assert.Equal(
            config.Replace($"age: {recipient}", $"age: {recipient},{Backup}", StringComparison.Ordinal),
            Encoding.UTF8.GetString(commit.Files[".sops.yaml"]));
        Assert.Equal(new[] { recipient, Backup }.Order(StringComparer.Ordinal), SopsFile.AgeRecipients(commit.Files["l1/app.env"]).Order(StringComparer.Ordinal));
        // The stub keeps the text without its last line break.
        Assert.Equal(
            "TOKEN=s3cret",
            Encoding.UTF8.GetString(await app.Sops.DecryptAsync(StackFilePath.Parse("l1/app.env"), commit.Files["l1/app.env"], ["AGE-SECRET-KEY-1TEST1"], Ct)));
        Assert.Contains("ReencryptionCommitted", await client.GetStringAsync("/api/audit?category=Secrets", Ct), StringComparison.Ordinal);

        var after = await (await client.PostAsJsonAsync("/api/reencryptions", new { dryRun = true }, Ct)).Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct);
        Assert.Equal("UpToDate", after.GetProperty("branches")[0].GetProperty("status").GetString());
        _ = repositoryId;
    }

    [Fact]
    public async Task Reencryption_is_for_administrators()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync();
        await SetUpRepositoryAsync(app, agent.EnvironmentId);
        await app.CreateUserAsync("alice", isAdmin: false);
        var alice = app.CreateClientAs("alice");

        // A public environment gives everyone a Viewer role: alice sees the stack, but administers nothing.
        await HttpAssert.StatusAsync(HttpStatusCode.Forbidden, alice.PostAsJsonAsync("/api/reencryptions", new { dryRun = true }, Ct));
        await HttpAssert.StatusAsync(
            HttpStatusCode.Forbidden, alice.PostAsJsonAsync("/api/recovery-keys", new { name = "mine", recipient = Backup, environmentId = agent.EnvironmentId }, Ct));
    }

    private static async Task<Guid> SetUpRepositoryAsync(AggregatorApp app, Guid environmentId)
    {
        var client = app.CreateClient();
        var connection = await client.PostAsJsonAsync(
            "/api/git-connections",
            new { name = "team", urlPrefix = "https://gitea.example.com/team/", accessToken = new { token = "gitea_read" }, allEnvironments = true },
            Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Created, connection);
        var connectionId = (await connection.Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct)).GetProperty("id").GetGuid();
        await HttpAssert.StatusAsync(
            HttpStatusCode.OK,
            client.PutAsJsonAsync($"/api/git-connections/{connectionId}/push-credential", new { userName = "forest-bot", token = "gitea_push_secret" }, Ct));
        var repository = await client.PostAsJsonAsync(
            "/api/repositories", new { name = "app-deploy", url = "https://gitea.example.com/team/app-deploy.git", connectionId }, Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Created, repository);
        var repositoryId = (await repository.Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct)).GetProperty("id").GetGuid();
        app.Git.Snapshot = new GitSnapshot(
            CommitSha.Parse(Head), [new SourceFile(StackFilePath.Parse("compose.yaml"), "services: {}\n"u8.ToArray(), IsExecutable: false)], []);
        var stack = await client.PostAsJsonAsync(
            $"/api/environments/{environmentId}/stacks", new { name = "app", repositoryId, branch = "main", composePath = "l1/compose.yaml" }, Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Created, stack);
        return repositoryId;
    }

    private static async Task<HttpClient> TokenClientAsync(AggregatorApp app)
    {
        var response = await app.CreateClient().PostAsJsonAsync("/api/me/tokens", new { name = "admin", readOnly = false }, Ct);
        var token = (await response.Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct)).GetProperty("token").GetString()!;
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Remove(AggregatorApp.DevUserHeader);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>Writes commits as file maps over the head's files; a push makes the commit the head.</summary>
    private sealed class StubFilesWriter : IGitWriter
    {
        public AggregatorApp App { get; set; } = null!;

        public ConcurrentBag<(string Sha, string Message, Dictionary<string, byte[]> Files)> Commits { get; } = [];

        public Task<CommitSha> CreateCommitAsync(
            GitRepository repository, GitFileCommit commit, Func<byte[], Task<string>> sign, CancellationToken cancellationToken)
        {
            var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(Guid.NewGuid().ToByteArray()));
            var files = commit.Files.ToDictionary(f => f.Path, f => f.Content!);
            Commits.Add((sha, commit.Message, files));
            foreach (var ((at, path), content) in App.Commits.Files.Where(f => f.Key.Commit == commit.Parent.Value).ToList())
            {
                App.Commits.Files[(sha, path)] = files.GetValueOrDefault(path, content);
            }

            return Task.FromResult(CommitSha.Parse(sha));
        }

        public Task PushAsync(GitRepository repository, GitAccess access, CommitSha commit, BranchName branch, CancellationToken cancellationToken)
        {
            Assert.Equal("gitea_push_secret", access.Credentials!.Token);
            App.Git.Snapshot = App.Git.Snapshot! with { Commit = commit };
            return Task.CompletedTask;
        }
    }

    private sealed class StubSigner : ICommitSigner
    {
        public Task<string> SignAsync(string privateKey, byte[] data, CancellationToken cancellationToken) =>
            Task.FromResult("-----BEGIN SSH SIGNATURE-----\nstub\n-----END SSH SIGNATURE-----\n");
    }

    private sealed class StubKey : ISshKeyGenerator
    {
        public Task<GeneratedSshKey> GenerateAsync(string comment, CancellationToken cancellationToken) =>
            Task.FromResult(new GeneratedSshKey(
                "-----BEGIN OPENSSH PRIVATE KEY-----stub",
                "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAINX3MltKY5wuuud0d6OKbOIYmZfhVtfR7HGKjMX7b8BU container-forest"));
    }
}
