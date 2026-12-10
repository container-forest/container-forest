using System.Net;
using System.Net.Http.Json;
using System.Text;
using ContainerForest.Aggregator.Application.Deployments;
using ContainerForest.Aggregator.Domain.Stacks;
using ContainerForest.Contracts.Agent;

namespace ContainerForest.Aggregator.Api.Tests;

/// <summary>The stack's Compose tab: files at a commit, the compose outline, changes against the head and drift on the host.</summary>
public class StackFilesTests
{
    private const string Deployed = "0123456789abcdef0123456789abcdef01234567";
    private const string Head = "89abcdef0123456789abcdef0123456789abcdef";

    private const string Compose = """
        services:
          web:
            image: nginx:1.27
            env_file: app.env
            volumes:
              - ./config:/etc/nginx/conf.d:ro
              - /var/lib/web:/srv
              - cache:/cache
              - ./data:/data
            secrets:
              - admin_password
            labels:
              caddy: https://files.example.com
              caddy.reverse_proxy: "web:80"
        volumes:
          cache:
        secrets:
          admin_password:
            file: ./secrets/admin_password
        """;

    private const string Sops = "TOKEN=ENC[AES256_GCM,data:x]\nsops_version=3.13.3\n";

    // A file without an extension is encrypted by sops in its binary format.
    private const string SopsBinary = """{"data":"ENC[AES256_GCM,data:x]","sops":{"version":"3.13.3"}}""";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Files_are_listed_with_what_may_be_shown_and_mounts_say_where_they_come_from()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync();
        app.Git.Snapshot = Snapshot(Head,
            ("compose.yaml", Compose),
            ("config/site.conf", "server { listen 80; }\n"),
            ("config/logo.png", "\u0000PNG"),
            ("app.env", Sops),
            ("secrets/admin_password", SopsBinary),
            (".gitattributes", "plain.env filter=forest\n"),
            ("plain.env", "TOKEN=oops\n"));
        var stack = await CreateStackAsync(app, agent);
        var bob = await app.CreateUserAsync("bob", isAdmin: false);
        var client = app.CreateClient();
        await HttpAssert.StatusAsync(HttpStatusCode.Created, client.PostAsJsonAsync(
            $"/api/users/{bob}/role-assignments", new { environmentId = agent.EnvironmentId, stackId = (Guid?)null, role = "Viewer" }, Ct));
        var viewer = app.CreateClientAs("bob");

        var tree = (await viewer.GetFromJsonAsync<TreeView>($"/api/stacks/{stack}/files", AggregatorApp.Json, Ct))!;

        Assert.Equal((Head, "l1", "compose.yaml"), (tree.Commit, tree.Directory, tree.ComposeFile));
        Assert.Equal(
            [
                (".gitattributes", "Text"), ("app.env", "Encrypted"), ("compose.yaml", "Text"), ("config/logo.png", "Binary"),
                ("config/site.conf", "Text"), ("plain.env", "Unencrypted"), ("secrets/admin_password", "Encrypted"),
            ],
            tree.Files.Select(f => (f.Path, f.Kind)));
        Assert.Equal("l1/app.env", tree.Files.Single(f => f.Path == "app.env").RepositoryPath);
        var mounts = tree.Compose!.Mounts.ToDictionary(m => m.Source ?? "", m => m);
        Assert.Equal(("Repository", "l1/config", true, 2, 6), (mounts["./config"].Kind, mounts["./config"].RepositoryPath, mounts["./config"].IsDirectory, mounts["./config"].Files, mounts["./config"].Line));
        Assert.True(mounts["./config"].ReadOnly);
        Assert.Equal("HostPath", mounts["/var/lib/web"].Kind);
        Assert.Equal("Volume", mounts["cache"].Kind);
        Assert.Equal("RuntimeData", mounts["./data"].Kind);
        Assert.Equal(("Secret", "/run/secrets/admin_password"), (mounts["admin_password"].Kind, mounts["admin_password"].Target));
        Assert.Equal(("env_file", "Secret", 4), (mounts["app.env"].Type, mounts["app.env"].Kind, mounts["app.env"].Line));
        var web = Assert.Single(tree.Compose.Services);
        Assert.Equal(("nginx:1.27", 3), (web.Image, web.ImageLine));
        Assert.Equal(("files.example.com", 13), (web.Hosts.Single().Host, web.Hosts.Single().Line));

        var conf = (await viewer.GetFromJsonAsync<ContentView>($"/api/stacks/{stack}/files/content?path=config/site.conf", AggregatorApp.Json, Ct))!;
        Assert.Equal("server { listen 80; }\n", conf.Text);
        foreach (var hidden in new[] { "app.env", "plain.env", "config/logo.png" })
        {
            var content = (await viewer.GetFromJsonAsync<ContentView>($"/api/stacks/{stack}/files/content?path={hidden}", AggregatorApp.Json, Ct))!;
            Assert.Null(content.Text);
        }

        await HttpAssert.StatusAsync(HttpStatusCode.NotFound, viewer.GetAsync($"/api/stacks/{stack}/files/content?path=../other/x", Ct));
        app.Commits.Descends = false;
        await HttpAssert.StatusAsync(HttpStatusCode.NotFound, viewer.GetAsync($"/api/stacks/{stack}/files?commit=1111111111111111111111111111111111111111", Ct));
    }

    [Fact]
    public async Task Changes_compare_the_deployed_commit_with_the_head_and_say_what_deploying_would_do()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync();
        const string v1 = "services:\n  web:\n    image: nginx:1.27\n  db:\n    image: postgres:17\n";
        app.Git.Snapshot = Snapshot(Deployed, ("compose.yaml", v1), ("conf/site.conf", "a\n"));
        var stack = await CreateStackAsync(app, agent);
        await DeployAsync(app, agent, stack);
        var client = app.CreateClient();
        Assert.Empty((await client.GetFromJsonAsync<ChangesView>($"/api/stacks/{stack}/files/changes", AggregatorApp.Json, Ct))!.Files);

        app.Git.Snapshots[Deployed] = app.Git.Snapshot;
        const string v2 = "services:\n  web:\n    image: nginx:1.28\n  db:\n    image: postgres:17\n  worker:\n    image: busybox\nvolumes:\n  jobs:\n";
        app.Git.Snapshot = Snapshot(Head, ("compose.yaml", v2), ("conf/site.conf", "b\n"), ("app.env", Sops));
        app.Commits.Commits[$"{Deployed}..{Head}"] = [new FileCommit(CommitSha.Parse(Head), "kotaku", DateTimeOffset.UnixEpoch, "Add a worker")];

        var changes = (await client.GetFromJsonAsync<ChangesView>($"/api/stacks/{stack}/files/changes", AggregatorApp.Json, Ct))!;

        Assert.Equal((Deployed, Head, "Add a worker"), (changes.From, changes.To, changes.Commits.Single().Subject));
        Assert.Equal([("app.env", "Added", "Encrypted"), ("compose.yaml", "Modified", "Text"), ("conf/site.conf", "Modified", "Text")],
            changes.Files.Select(f => (f.Path, f.Change, f.Kind)));
        var encrypted = changes.Files.Single(f => f.Path == "app.env");
        Assert.Null(encrypted.Before);
        Assert.Null(encrypted.After);
        Assert.Equal(("a\n", "b\n"), (changes.Files.Single(f => f.Path == "conf/site.conf").Before, changes.Files.Single(f => f.Path == "conf/site.conf").After));
        Assert.Equal([("web", "Recreate", "image"), ("worker", "Create", "added")], changes.Effects.Select(e => (e.Service, e.Kind, e.Reason)));
        Assert.Equal(["jobs"], changes.NewVolumes);
    }

    [Fact]
    public async Task Drift_names_the_deployed_files_that_differ_on_the_host()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync();
        const string compose = "services:\n  web:\n    image: nginx:1.27\n";
        app.Git.Snapshot = Snapshot(Deployed, ("docker-compose.yml", compose), ("conf/site.conf", "a\n"), ("conf/extra.conf", "x\n"));
        var stack = await CreateStackAsync(app, agent, "l1/docker-compose.yml");
        await DeployAsync(app, agent, stack);
        var client = app.CreateClient();

        var request = client.GetFromJsonAsync<DriftView>($"/api/stacks/{stack}/files/drift", AggregatorApp.Json, Ct);
        var command = await agent.ReceiveAsync();
        Assert.Equal(("web", ControllerMessage.BodyOneofCase.HashStackFiles), (command.HashStackFiles.StackName, command.BodyCase));
        await agent.SendAsync(new AgentMessage
        {
            Result = new CommandResult
            {
                RequestId = command.RequestId,
                StackFileHashes = new StackFileHashes
                {
                    Deployed = true,
                    Files =
                    {
                        Hash("compose.yaml", compose),
                        Hash("conf/site.conf", "edited by hand\n"),
                        new StackFileHash { Path = "conf/extra.conf", State = StackFileState.Missing },
                    },
                },
            },
        });
        var drift = (await request)!;

        Assert.True(drift.Checked);
        Assert.Equal((Deployed, 3), (drift.Commit, drift.FilesChecked));
        Assert.Equal([("conf/extra.conf", "Missing"), ("conf/site.conf", "Changed")], drift.Files.Select(f => (f.Path, f.State)));

        // An agent without the command answers that it does not know it.
        var old = client.GetFromJsonAsync<DriftView>($"/api/stacks/{stack}/files/drift", AggregatorApp.Json, Ct);
        var unknown = await agent.ReceiveAsync();
        await agent.SendAsync(new AgentMessage
        {
            Result = new CommandResult
            {
                RequestId = unknown.RequestId, Error = new CommandError { Code = ErrorCode.Unsupported, Message = "unknown command" },
            },
        });
        var unsupported = (await old)!;
        Assert.False(unsupported.Checked);
        Assert.Contains("too old", unsupported.Unavailable, StringComparison.Ordinal);
    }

    private static StackFileHash Hash(string path, string content) =>
        new() { Path = path, State = StackFileState.Present, BlobSha = GitObjects.BlobSha(Encoding.UTF8.GetBytes(content)) };

    private static async Task DeployAsync(AggregatorApp app, FakeAgent agent, Guid stack)
    {
        var client = app.CreateClient();
        await HttpAssert.StatusAsync(HttpStatusCode.Accepted, client.PostAsJsonAsync($"/api/stacks/{stack}/deployments", new { pull = false }, Ct));
        var command = await agent.ReceiveAsync();
        await agent.SendAsync(new AgentMessage { Result = new CommandResult { RequestId = command.RequestId } });
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var view = await client.GetFromJsonAsync<StackDeployedView>($"/api/stacks/{stack}", AggregatorApp.Json, Ct);
            if (view!.DeployedCommit is not null)
            {
                return;
            }

            await Task.Delay(50, Ct);
        }

        Assert.Fail("The stack was not deployed.");
    }

    private static GitSnapshot Snapshot(string commit, params (string Path, string Content)[] files) => new(
        CommitSha.Parse(commit),
        files.Select(f => new SourceFile(StackFilePath.Parse(f.Path), Encoding.UTF8.GetBytes(f.Content), IsExecutable: false)).ToList(),
        [],
        Subject: "Deploy web");

    private static async Task<Guid> CreateStackAsync(AggregatorApp app, FakeAgent agent, string composePath = "l1/compose.yaml")
    {
        var client = app.CreateClient();
        var repository = await client.PostAsJsonAsync(
            "/api/repositories", new { name = $"infra-{Guid.NewGuid():N}", url = "https://git.example.com/infra.git" }, Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Created, repository);
        var repositoryId = (await repository.Content.ReadFromJsonAsync<IdView>(AggregatorApp.Json, Ct))!.Id;
        var stack = await client.PostAsJsonAsync(
            $"/api/environments/{agent.EnvironmentId}/stacks", new { name = "web", repositoryId, branch = "main", composePath }, Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Created, stack);
        return (await stack.Content.ReadFromJsonAsync<IdView>(AggregatorApp.Json, Ct))!.Id;
    }

    private sealed record IdView(Guid Id);

    private sealed record StackDeployedView(string? DeployedCommit);

    private sealed record FileView(string Path, string RepositoryPath, string Kind);

    private sealed record MountView(string Service, string Type, string? Source, string? Target, bool ReadOnly, string Kind, string? RepositoryPath, bool IsDirectory, int Files, int Line);

    private sealed record HostView(string Host, int Line);

    private sealed record ServiceView(string Name, string? Image, int ImageLine, HostView[] Hosts);

    private sealed record ComposeView(ServiceView[] Services, MountView[] Mounts);

    private sealed record TreeView(string Commit, string Directory, string ComposeFile, FileView[] Files, ComposeView? Compose);

    private sealed record ContentView(FileView File, string? Text);

    private sealed record CommitView(string Commit, string Subject);

    private sealed record ChangeView(string Path, string Change, string Kind, string? Before, string? After);

    private sealed record EffectView(string Service, string Kind, string Reason);

    private sealed record ChangesView(string? From, string To, CommitView[] Commits, ChangeView[] Files, EffectView[] Effects, string[] NewVolumes);

    private sealed record DriftFileView(string Path, string State);

    private sealed record DriftView(string? Commit, bool Checked, string? Unavailable, int FilesChecked, DriftFileView[] Files);
}
