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

/// <summary>Editing a stack's plain files in the panel (ADR-0028) through the API, with git reads and writes stubbed.</summary>
public class StackFileEditTests
{
    private const string Head = "0123456789abcdef0123456789abcdef01234567";
    private const string Older = "1111111111111111111111111111111111111111";
    private const string Compose = "services:\n  web:\n    image: nginx:1.27\n    volumes:\n      - ./config:/etc/nginx/conf.d:ro\n";
    private const string Sops = "TOKEN=ENC[AES256_GCM,data:x]\nsops_version=3.13.3\n";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Dry_run_shows_the_change_and_commit_deploys_exactly_that_commit()
    {
        var (app, writer) = Create();
        await using var __ = app;
        await using var agent = await app.EnrollAndConnectAsync();
        var stack = await SetUpAsync(app, agent, withSecrets: false);
        var client = app.CreateClient();
        var tree = await client.GetFromJsonAsync<JsonElement>($"/api/stacks/{stack}/files", AggregatorApp.Json, Ct);
        Assert.True(tree.GetProperty("editing").GetProperty("canEdit").GetBoolean());
        Assert.False(tree.GetProperty("editing").GetProperty("needsConfirmation").GetBoolean());
        object[] files =
        [
            new { path = "compose.yaml", content = Compose.Replace("nginx:1.27", "nginx:1.28", StringComparison.Ordinal) },
            new { path = "config/extra.conf", content = "gzip on;\n" },
            new { path = "config/old.conf", content = (string?)null },
        ];

        var preview = await EditAsync(client, stack, new { baseCommit = Head, files, dryRun = true });

        Assert.False(preview.Committed);
        Assert.Empty(writer.Commits);
        Assert.Equal(
            [("compose.yaml", "Modified"), ("config/extra.conf", "Added"), ("config/old.conf", "Removed")],
            preview.Files.Select(f => (f.Path, f.Change)));
        Assert.Equal(("web", "Recreate", "image"), (preview.Effects.Single().Service, preview.Effects.Single().Kind, preview.Effects.Single().Reason));

        var result = await EditAsync(client, stack, new { baseCommit = Head, files });

        Assert.True(result.Committed);
        var commit = Assert.Single(writer.Commits);
        Assert.Equal((result.Commit, "admin", "container-forest"), (commit.Sha, commit.Author, commit.Committer));
        Assert.StartsWith("files: edit 3 files\n\nForest-File-Edit: ", commit.Message, StringComparison.Ordinal);
        Assert.Equal(
            [("l1/compose.yaml", false, false), ("l1/config/extra.conf", false, true), ("l1/config/old.conf", true, false)],
            commit.Changes.Select(c => (c.Path, c.Content is null, c.MayCreate)));
        Assert.Equal(result.Commit, Assert.Single(writer.Pushed));

        var command = await agent.ReceiveAsync();
        Assert.Equal(result.Commit, command.DeployStack.CommitSha);
        Assert.Equal("gzip on;\n", command.DeployStack.Files.Single(f => f.Path == "config/extra.conf").Content.ToStringUtf8());
        Assert.DoesNotContain(command.DeployStack.Files, f => f.Path == "config/old.conf");
        await command.RespondAsync(agent);
        var deployment = await client.GetFromJsonAsync<JsonElement>($"/api/deployments/{result.DeploymentId}", AggregatorApp.Json, Ct);
        Assert.Equal("FileEdit", deployment.GetProperty("trigger").GetString());
        var audit = await client.GetStringAsync("/api/audit?category=Stacks", Ct);
        Assert.Contains("StackFilesEdited", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("gzip on", audit, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("app.env", "TOKEN=plain\n", "sops file")]
    [InlineData("plain.env", "TOKEN=x\n", "git filter")]
    [InlineData(".gitattributes", "", "decides what is encrypted")]
    [InlineData(".sops.yaml", "", "decides what is encrypted")]
    [InlineData("compose.yaml", "- not\n- a mapping\n", "YAML mapping")]
    [InlineData("compose.yaml", null, "cannot be deleted")]
    [InlineData("config/site.conf/inner", "x\n", "inside the file")]
    [InlineData("config", "x\n", "is a directory")]
    [InlineData("link", "x\n", "link or a submodule")]
    [InlineData("../escape", "x\n", "relative path")]
    [InlineData("new.env", "TOKEN=ENC[AES256_GCM,data:x]\nsops_version=3.13.3\n", "sops file")]
    [InlineData("bin.dat", "a\u0000b", "without NUL")]
    [InlineData("config/site.conf", "server { listen 80; }\n", "changes nothing")]
    public async Task Edits_outside_the_rules_are_refused(string path, string? content, string reason)
    {
        var (app, writer) = Create();
        await using var __ = app;
        await using var agent = await app.EnrollAndConnectAsync();
        var stack = await SetUpAsync(app, agent);
        var client = app.CreateClient();

        var response = await client.PutAsJsonAsync($"/api/stacks/{stack}/files", new { baseCommit = Head, files = new[] { new { path, content } } }, Ct);

        await HttpAssert.StatusAsync(HttpStatusCode.BadRequest, response);
        Assert.Contains(reason, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Empty(writer.Commits);
    }

    [Fact]
    public async Task A_file_changed_since_it_was_opened_is_a_conflict_but_other_changes_are_not()
    {
        var (app, writer) = Create();
        await using var __ = app;
        await using var agent = await app.EnrollAndConnectAsync();
        var stack = await SetUpAsync(app, agent);
        var client = app.CreateClient();
        app.Git.Snapshots[Older] = Snapshot(Older, ("compose.yaml", Compose), ("config/site.conf", "server { }\n"), ("config/old.conf", "old\n"));

        var changed = await client.PutAsJsonAsync(
            $"/api/stacks/{stack}/files",
            new { baseCommit = Older, files = new[] { new { path = "config/site.conf", content = "server { gzip on; }\n" } } },
            Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Conflict, changed);
        Assert.Contains("'config/site.conf' changed since you opened them", await changed.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        var other = await EditAsync(client, stack, new { baseCommit = Older, files = new[] { new { path = "compose.yaml", content = Compose + "# note\n" } } });
        Assert.True(other.Committed);
        Assert.Single(writer.Commits);
    }

    [Fact]
    public async Task Viewer_and_api_token_cannot_edit_and_signed_stacks_need_a_confirmation()
    {
        var (app, writer) = Create();
        await using var __ = app;
        await using var agent = await app.EnrollAndConnectAsync();
        var stack = await SetUpAsync(app, agent);
        var client = app.CreateClient();
        var edit = new { baseCommit = Head, files = new[] { new { path = "config/site.conf", content = "server { gzip on; }\n" } } };
        var bob = await app.CreateUserAsync("bob", isAdmin: false);
        await HttpAssert.StatusAsync(HttpStatusCode.Created, client.PostAsJsonAsync(
            $"/api/users/{bob}/role-assignments", new { environmentId = agent.EnvironmentId, stackId = (Guid?)null, role = "Viewer" }, Ct));
        var viewer = app.CreateClientAs("bob");

        var tree = await viewer.GetFromJsonAsync<JsonElement>($"/api/stacks/{stack}/files", AggregatorApp.Json, Ct);
        Assert.False(tree.GetProperty("editing").GetProperty("canEdit").GetBoolean());
        await HttpAssert.StatusAsync(HttpStatusCode.Forbidden, viewer.PutAsJsonAsync($"/api/stacks/{stack}/files", edit, Ct));

        var token = await client.PostAsJsonAsync("/api/me/tokens", new { name = "ci", readOnly = false }, Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Created, token);
        var withToken = app.CreateClientAs(null);
        withToken.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", (await token.Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct)).GetProperty("token").GetString());
        await HttpAssert.StatusAsync(HttpStatusCode.Forbidden, withToken.PutAsJsonAsync($"/api/stacks/{stack}/files", edit, Ct));

        await HttpAssert.StatusAsync(HttpStatusCode.OK, client.PutAsJsonAsync($"/api/stacks/{stack}/require-signed-commits", new { enabled = true }, Ct));
        tree = await client.GetFromJsonAsync<JsonElement>($"/api/stacks/{stack}/files", AggregatorApp.Json, Ct);
        Assert.True(tree.GetProperty("editing").GetProperty("needsConfirmation").GetBoolean());
        await HttpAssert.StatusAsync(HttpStatusCode.Forbidden, client.PutAsJsonAsync($"/api/stacks/{stack}/files", edit, Ct));
        Assert.Empty(writer.Commits);
    }

    [Fact]
    public async Task Without_a_push_token_editing_is_unavailable()
    {
        var (app, _) = Create();
        await using var __ = app;
        await using var agent = await app.EnrollAndConnectAsync();
        var stack = await SetUpAsync(app, agent, pushToken: false);
        var client = app.CreateClient();

        var tree = await client.GetFromJsonAsync<JsonElement>($"/api/stacks/{stack}/files", AggregatorApp.Json, Ct);

        Assert.False(tree.GetProperty("editing").GetProperty("canEdit").GetBoolean());
        Assert.Contains("no push token", tree.GetProperty("editing").GetProperty("unavailable").GetString(), StringComparison.Ordinal);
        var response = await client.PutAsJsonAsync(
            $"/api/stacks/{stack}/files", new { baseCommit = Head, files = new[] { new { path = "config/site.conf", content = "x\n" } } }, Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.BadRequest, response);
    }

    private static (AggregatorApp App, StubFileWriter Writer) Create()
    {
        StubFileWriter? writer = null;
        var app = new AggregatorApp
        {
            Customize = builder => builder.ConfigureTestServices(services =>
            {
                services.Replace(ServiceDescriptor.Singleton<ICommitSigner>(new StubSigner()));
                services.Replace(ServiceDescriptor.Singleton<IGitWriter>(sp => writer!));
            }),
        };
        writer = new StubFileWriter(app);
        return (app, writer);
    }

    /// <summary>A stack "web" in l1/ of a repository with a git connection, with a push token unless told otherwise.</summary>
    /// <param name="withSecrets">Also a sops file and a file the git filter should have encrypted, which would fail a deployment.</param>
    private static async Task<Guid> SetUpAsync(AggregatorApp app, FakeAgent agent, bool pushToken = true, bool withSecrets = true)
    {
        var client = app.CreateClient();
        var connection = await client.PostAsJsonAsync(
            "/api/git-connections",
            new { name = "team", urlPrefix = "https://gitea.example.com/team/", accessToken = new { token = "gitea_read" }, allEnvironments = true },
            Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Created, connection);
        var connectionId = (await connection.Content.ReadFromJsonAsync<IdView>(AggregatorApp.Json, Ct))!.Id;
        if (pushToken)
        {
            await HttpAssert.StatusAsync(
                HttpStatusCode.OK,
                client.PutAsJsonAsync($"/api/git-connections/{connectionId}/push-credential", new { userName = "forest-bot", token = "gitea_push_secret" }, Ct));
        }

        var repository = await client.PostAsJsonAsync(
            "/api/repositories", new { name = "app-deploy", url = "https://gitea.example.com/team/app-deploy.git", connectionId }, Ct);
        var repositoryId = (await repository.Content.ReadFromJsonAsync<IdView>(AggregatorApp.Json, Ct))!.Id;
        (string, string)[] files = [("compose.yaml", Compose), ("config/site.conf", "server { listen 80; }\n"), ("config/old.conf", "old\n")];
        (string, string)[] secrets = [("app.env", Sops), (".gitattributes", "plain.env filter=forest\n"), ("plain.env", "TOKEN=oops\n")];
        app.Git.Snapshot = Snapshot(Head, withSecrets ? [.. files, .. secrets] : files) with { SkippedPaths = ["link"] };

        var created = await client.PostAsJsonAsync(
            $"/api/environments/{agent.EnvironmentId}/stacks", new { name = "web", repositoryId, branch = "main", composePath = "l1/compose.yaml" }, Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Created, created);
        return (await created.Content.ReadFromJsonAsync<IdView>(AggregatorApp.Json, Ct))!.Id;
    }

    private static async Task<EditView> EditAsync(HttpClient client, Guid stackId, object edit)
    {
        var response = await client.PutAsJsonAsync($"/api/stacks/{stackId}/files", edit, Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.OK, response);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return (await response.Content.ReadFromJsonAsync<EditView>(AggregatorApp.Json, Ct))!;
    }

    private static GitSnapshot Snapshot(string commit, params (string Path, string Content)[] files) => new(
        CommitSha.Parse(commit),
        files.Select(f => new SourceFile(StackFilePath.Parse(f.Path), Encoding.UTF8.GetBytes(f.Content), IsExecutable: false)).ToList(),
        [],
        Subject: "Deploy web");

    private sealed record IdView(Guid Id);

    private sealed record ChangeView(string Path, string Change);

    private sealed record EffectView(string Service, string Kind, string Reason);

    private sealed record EditView(bool Committed, string? Commit, Guid? DeploymentId, ChangeView[] Files, EffectView[] Effects);

    private sealed class StubSigner : ICommitSigner
    {
        public Task<string> SignAsync(string privateKey, byte[] data, CancellationToken cancellationToken) =>
            Task.FromResult("-----BEGIN SSH SIGNATURE-----\nstub\n-----END SSH SIGNATURE-----\n");
    }

    /// <summary>Makes commits without git: after the push the stub git source serves the edited tree as the branch head.</summary>
    private sealed class StubFileWriter(AggregatorApp app) : IGitWriter
    {
        private readonly ConcurrentDictionary<string, GitSnapshot> made = new();

        public ConcurrentQueue<(string Sha, string Message, string Author, string Committer, IReadOnlyList<GitFileChange> Changes)> Commits { get; } = new();

        public List<string> Pushed { get; } = [];

        public Task<CommitSha> CreateCommitAsync(
            GitRepository repository, GitFileCommit commit, Func<byte[], Task<string>> sign, CancellationToken cancellationToken)
        {
            var sha = CommitSha.Parse(Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(Guid.NewGuid().ToByteArray())));
            var files = app.Git.Snapshot!.Files.ToDictionary(f => "l1/" + f.Path.Value, f => f, StringComparer.Ordinal);
            foreach (var change in commit.Changes)
            {
                if (change.Content is null)
                {
                    files.Remove(change.Path);
                }
                else
                {
                    files[change.Path] = new SourceFile(StackFilePath.Parse(change.Path[3..]), change.Content, IsExecutable: false);
                }
            }

            made[sha.Value] = app.Git.Snapshot with { Commit = sha, Files = files.Values.ToList() };
            Commits.Enqueue((sha.Value, commit.Message, commit.AuthorName, commit.CommitterName ?? commit.AuthorName, commit.Changes.ToList()));
            return Task.FromResult(sha);
        }

        public Task PushAsync(GitRepository repository, GitAccess access, CommitSha commit, BranchName branch, CancellationToken cancellationToken)
        {
            Assert.Equal("gitea_push_secret", access.Credentials!.Token);
            Pushed.Add(commit.Value);
            app.Git.Snapshot = made[commit.Value];
            return Task.CompletedTask;
        }
    }
}
