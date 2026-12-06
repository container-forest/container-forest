using System.CommandLine;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ContainerForest.Aggregator.Application.Deployments;
using ContainerForest.Aggregator.Application.Images;
using ContainerForest.Aggregator.Domain.Stacks;
using ContainerForest.Cli.Api;
using ContainerForest.Cli.Commands;
using ContainerForest.Cli.Configuration;
using ContainerForest.Cli.Login;
using ContainerForest.Contracts.Agent;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ContainerForest.Aggregator.Api.Tests;

/// <summary>The forest CLI (ADR-0008) against the aggregator in memory, with a fake agent behind it.</summary>
public sealed class CliEndToEndTests : IDisposable
{
    private readonly string configDirectory = Path.Combine(Path.GetTempPath(), $"forest-cli-{Guid.NewGuid():N}");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(configDirectory))
        {
            Directory.Delete(configDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Login_through_the_browser_saves_a_token_the_next_command_uses()
    {
        await using var app = new AggregatorApp();
        var browser = new ApprovingBrowser(app);

        var login = await RunAsync(app, browser, "", "login", "http://localhost");
        var whoami = await RunAsync(app, browser, "", "whoami", "-o", "json");

        Assert.Equal(0, login.ExitCode);
        Assert.Contains("Logged in to http://localhost/ as admin", login.Error);
        Assert.Equal(0, whoami.ExitCode);
        Assert.Equal(AggregatorApp.AdminUserName, JsonDocument.Parse(whoami.Output).RootElement.GetProperty("userName").GetString());
        Assert.Contains("\"loggedIn\":true", (await RunAsync(app, browser, "", "context", "list", "-o", "json")).Output);
    }

    [Fact]
    public async Task Logout_revokes_the_token_on_the_server()
    {
        await using var app = new AggregatorApp();
        var token = await CreateTokenAsync(app);
        await RunAsync(app, null, token, "login", "http://localhost", "--with-token");

        var logout = await RunAsync(app, null, "", "logout");
        var afterwards = await RunAsync(app, null, "", "--url", "http://localhost", "--token", token, "whoami");

        Assert.Equal(0, logout.ExitCode);
        Assert.Equal(3, afterwards.ExitCode);
    }

    [Fact]
    public async Task Containers_of_the_only_environment_are_listed()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync();
        var token = await CreateTokenAsync(app);

        var listing = RunAsync(app, null, "", "--url", "http://localhost", "--token", token, "container", "list");
        var request = await agent.ReceiveAsync();
        await agent.SendAsync(new AgentMessage
        {
            Result = new CommandResult
            {
                RequestId = request.RequestId,
                Containers = new ContainerList
                {
                    Items = { new ContainerInfo { Id = "c1", Name = "web-app-1", State = global::ContainerForest.Contracts.Agent.ContainerState.Running, Image = "nginx:1.27" } },
                },
            },
        });
        var result = await listing;

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("web-app-1", result.Output);
        Assert.Contains("running", result.Output);
    }

    [Fact]
    public async Task Container_and_host_usage_come_from_the_latest_sample()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync();
        var token = await CreateTokenAsync(app);
        await agent.SendAsync(new AgentMessage
        {
            Metrics = new MetricsSample
            {
                TimestampUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Host = new HostMetrics
                {
                    CpuCount = 4, HasRates = true, CpuUserRatio = 0.5, MemoryTotalBytes = 8L << 30, MemoryAvailableBytes = 6L << 30,
                    Filesystems = { new FilesystemMetrics { MountPoint = "/", Device = "/dev/sda1", Type = "ext4", TotalBytes = 100L << 30, UsedBytes = 40L << 30, AvailableBytes = 60L << 30 } },
                },
                Containers =
                {
                    new ContainerMetrics
                    {
                        ContainerId = "c1", Name = "web-app-1", StackName = "web", HasRates = true, CpuCores = 1.5,
                        MemoryWorkingSetBytes = 256L << 20, MemoryLimitBytes = 512L << 20, Pids = 7,
                    },
                },
            },
        });
        await WaitForMetricsAsync(app, agent.EnvironmentId);

        var containers = await RunAsync(app, null, "", "--url", "http://localhost", "--token", token, "container", "stats");
        var host = await RunAsync(app, null, "", "--url", "http://localhost", "--token", token, "env", "stats");

        Assert.True(containers.ExitCode == 0, containers.Error);
        Assert.Contains("web-app-1", containers.Output);
        Assert.Contains("150%", containers.Output);
        Assert.Contains("256MiB / 512MiB", containers.Output);
        Assert.Contains("50%", containers.Output);
        Assert.True(host.ExitCode == 0, host.Error);
        Assert.Contains("50% of 4 cores", host.Output);
        Assert.Contains("2.0GiB / 8.0GiB", host.Output);
        Assert.Contains("/dev/sda1", host.Output);
    }

    private static async Task WaitForMetricsAsync(AggregatorApp app, Guid environmentId)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var current = await app.CreateClient().GetFromJsonAsync<JsonElement>($"/api/environments/{environmentId}/metrics/current", AggregatorApp.Json, Ct);
            if (current.GetProperty("at").ValueKind == JsonValueKind.String)
            {
                return;
            }

            await Task.Delay(100, Ct);
        }

        throw new TimeoutException("The aggregator did not take the sample.");
    }

    [Fact]
    public async Task Deploy_follows_the_deployment_and_prints_its_log()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync();
        await CreateStackAsync(app, agent);
        var token = await CreateTokenAsync(app);

        var deploying = RunAsync(app, null, "", "--url", "http://localhost", "--token", token, "stack", "deploy", "web", "--pull");
        var command = await agent.ReceiveAsync();
        Assert.Equal(PullPolicy.Always, command.DeployStack.Pull);
        await agent.SendAsync(new AgentMessage { Progress = new CommandProgress { RequestId = command.RequestId, Line = "Container web-web-1 Started" } });
        await agent.SendAsync(new AgentMessage { Result = new CommandResult { RequestId = command.RequestId } });
        var result = await deploying;

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Container web-web-1 Started", result.Output);
        Assert.Contains("Deployed 0123456789ab.", result.Error);
    }

    [Fact]
    public async Task Rollback_takes_a_commit_prefix_from_the_history_and_release_hold_ends_the_hold()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync();
        await CreateStackAsync(app, agent);
        var token = await CreateTokenAsync(app);
        string[] connection = ["--url", "http://localhost", "--token", token];

        var deploying = RunAsync(app, null, "", [.. connection, "stack", "deploy", "web"]);
        var first = await agent.ReceiveAsync();
        await agent.SendAsync(new AgentMessage { Result = new CommandResult { RequestId = first.RequestId } });
        Assert.Equal(0, (await deploying).ExitCode);

        var unknown = await RunAsync(app, null, "", [.. connection, "stack", "rollback", "web", "--to", "fffffff"]);
        Assert.Equal(1, unknown.ExitCode);
        Assert.Contains("None of the recent successful deployments", unknown.Error);

        var rollingBack = RunAsync(app, null, "", [.. connection, "stack", "rollback", "web", "--to", "0123456"]);
        var command = await agent.ReceiveAsync();
        Assert.Equal("0123456789abcdef0123456789abcdef01234567", command.DeployStack.CommitSha);
        await agent.SendAsync(new AgentMessage { Result = new CommandResult { RequestId = command.RequestId } });
        Assert.Equal(0, (await rollingBack).ExitCode);

        var shown = await RunAsync(app, null, "", [.. connection, "stack", "show", "web"]);
        Assert.Contains("at 0123456789ab since", shown.Output);

        var released = await RunAsync(app, null, "", [.. connection, "stack", "release-hold", "web"]);
        Assert.Equal(0, released.ExitCode);
        Assert.Contains("no longer held", released.Output);
    }

    [Fact]
    public async Task Read_only_token_cannot_deploy()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync();
        await CreateStackAsync(app, agent);
        var token = await CreateTokenAsync(app, readOnly: true);

        var result = await RunAsync(app, null, "", "--url", "http://localhost", "--token", token, "stack", "deploy", "web");

        Assert.Equal(4, result.ExitCode);
        Assert.Contains("read-only", result.Error);
    }

    [Fact]
    public async Task Destructive_command_needs_confirmation()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync();
        await CreateStackAsync(app, agent);
        var token = await CreateTokenAsync(app);

        var result = await RunAsync(app, null, "", "--url", "http://localhost", "--token", token, "stack", "down", "web");

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("--yes", result.Error);
    }

    [Fact]
    public async Task Administrator_creates_a_user_with_a_role_from_the_command_line()
    {
        await using var app = new AggregatorApp();
        var environment = await app.CreateEnvironmentAsync("r2");
        var token = await CreateTokenAsync(app);
        string[] connection = ["--url", "http://localhost", "--token", token];

        var created = await RunAsync(app, null, "a long enough password\n", [.. connection, "user", "create", "alice"]);
        var granted = await RunAsync(app, null, "", [.. connection, "user", "role", "grant", "alice", "-e", "r2", "--role", "operator"]);
        var shown = await RunAsync(app, null, "", [.. connection, "user", "show", "alice", "-o", "json"]);

        Assert.Equal(0, created.ExitCode);
        Assert.Equal(0, granted.ExitCode);
        var role = Assert.Single(JsonDocument.Parse(shown.Output).RootElement.GetProperty("roleAssignments").EnumerateArray());
        Assert.Equal("Operator", role.GetProperty("role").GetString());
        Assert.Equal(environment.Id, role.GetProperty("environmentId").GetGuid());
    }

    [Fact]
    public async Task Compose_policy_and_stack_allowances_are_set_from_the_command_line()
    {
        await using var app = new AggregatorApp();
        var environment = await app.CreateEnvironmentAsync("r2");
        var token = await CreateTokenAsync(app);
        string[] connection = ["--url", "http://localhost", "--token", token];
        var repository = await app.CreateClient().PostAsJsonAsync("/api/repositories", new { name = "infra", url = "https://git.example.com/infra.git" }, Ct);
        var repositoryId = (await repository.Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct)).GetProperty("id").GetGuid();
        await app.CreateClient().PostAsJsonAsync(
            $"/api/environments/{environment.Id}/stacks", new { name = "web", repositoryId, branch = "main", composePath = "compose.yaml" }, Ct);

        var set = await RunAsync(app, null, "", [.. connection, "env", "policy", "set", "-e", "r2", "--mode", "Audit", "--allow", "network:proxy"]);
        var shown = await RunAsync(app, null, "", [.. connection, "env", "policy", "show", "-e", "r2", "-o", "json"]);
        var allowed = await RunAsync(app, null, "", [.. connection, "stack", "policy", "allow", "-e", "r2", "web", "docker-socket", "port:443"]);
        var key = await RunAsync(app, null, "", [.. connection, "env", "key", "list", "-e", "r2"]);
        var invalid = await RunAsync(app, null, "", [.. connection, "stack", "policy", "allow", "-e", "r2", "web", "everything"]);

        Assert.True(set.ExitCode == 0, set.Error);
        var policy = JsonDocument.Parse(shown.Output).RootElement;
        Assert.Equal("Audit", policy.GetProperty("mode").GetString());
        Assert.Equal(["network:proxy"], policy.GetProperty("allowances").EnumerateArray().Select(a => a.GetString()));
        Assert.True(allowed.ExitCode == 0, allowed.Error);
        Assert.Contains("docker-socket, port:443", allowed.Output + allowed.Error, StringComparison.Ordinal);
        Assert.Equal(0, key.ExitCode);
        Assert.NotEqual(0, invalid.ExitCode);
        Assert.Contains("not a compose policy allowance", invalid.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Backup_status_and_run_work_from_the_command_line()
    {
        await using var app = new AggregatorApp();
        var token = await CreateTokenAsync(app);
        string[] connection = ["--url", "http://localhost", "--token", token];

        var status = await RunAsync(app, null, "", [.. connection, "backup", "status"]);
        Assert.Equal(0, status.ExitCode);
        Assert.Contains("Enabled", status.Output);

        // Nothing is configured, so the aggregator refuses to start one, and the command says why.
        var run = await RunAsync(app, null, "", [.. connection, "backup", "run"]);
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("not configured", run.Error);
    }

    [Fact]
    public async Task Verify_token_prints_only_the_signature_on_stdout_and_json_with_o_json()
    {
        await using var app = new AggregatorApp
        {
            Customize = builder => builder.ConfigureTestServices(services =>
            {
                services.Replace(ServiceDescriptor.Singleton<ISshKeyGenerator>(new FixedKey()));
                services.Replace(ServiceDescriptor.Singleton<IKeyOwnershipSigner>(new FixedSignature()));
            }),
        };
        var token = await CreateTokenAsync(app);
        string[] connection = ["--url", "http://localhost", "--token", token];
        const string challenge = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

        var text = await RunAsync(app, null, "", [.. connection, "system", "signing-key", "verify-token", challenge]);
        Assert.Equal(0, text.ExitCode);
        Assert.Equal(FixedSignature.Signature, text.Output);
        Assert.Contains("SHA256:", text.Error, StringComparison.Ordinal);
        Assert.Contains("every minute", text.Error, StringComparison.Ordinal);

        var json = await RunAsync(app, null, "", [.. connection, "system", "signing-key", "verify-token", challenge, "-o", "json"]);
        Assert.Equal(0, json.ExitCode);
        var signed = JsonDocument.Parse(json.Output).RootElement;
        Assert.Equal("gitea", signed.GetProperty("namespace").GetString());
        Assert.Equal(FixedSignature.Signature, signed.GetProperty("signature").GetString());

        var refused = await RunAsync(app, null, "", [.. connection, "system", "signing-key", "verify-token", "not-a-token"]);
        Assert.NotEqual(0, refused.ExitCode);
        Assert.Contains("letters and digits", refused.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Repository_and_notification_rule_are_added_from_the_command_line()
    {
        await using var app = new AggregatorApp();
        await app.CreateEnvironmentAsync("r2");
        var token = await CreateTokenAsync(app);
        string[] connection = ["--url", "http://localhost", "--token", token];

        var repository = await RunAsync(app, null, "", [.. connection, "repo", "add", "app", "--url", "https://git.example.com/app.git"]);
        var repositories = await RunAsync(app, null, "", [.. connection, "repo", "list"]);
        await RunAsync(app, null, "", [.. connection, "notification", "channel", "add", "ops", "--discord-channel", "123456789012345678"]);
        var rule = await RunAsync(app, null, "", [.. connection, "notification", "rule", "add", "ops", "--event", "all", "-e", "r2"]);
        var rules = await RunAsync(app, null, "", [.. connection, "notification", "rule", "list", "ops", "-o", "json"]);

        Assert.Equal(0, repository.ExitCode);
        Assert.Contains("https://git.example.com/app.git", repositories.Output);
        Assert.Equal(0, rule.ExitCode);
        Assert.Equal(12, Assert.Single(JsonDocument.Parse(rules.Output).RootElement.EnumerateArray()).GetProperty("events").GetArrayLength());
    }

    [Fact]
    public async Task Administrators_restricted_token_cannot_manage_users()
    {
        await using var app = new AggregatorApp();
        var environment = await app.CreateEnvironmentAsync("r2");
        var response = await app.CreateClient().PostAsJsonAsync(
            "/api/me/tokens", new { name = "ci", readOnly = false, environmentIds = new[] { environment.Id } }, Ct);
        var token = (await response.Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct)).GetProperty("token").GetString()!;

        var result = await RunAsync(app, null, "", "--url", "http://localhost", "--token", token, "user", "list");

        Assert.Equal(4, result.ExitCode);
        Assert.Contains("limited to some environments", result.Error);
    }

    [Fact]
    public async Task Secrets_init_writes_the_environment_key_and_the_git_filter_works_through_the_aggregator()
    {
        await using var app = new AggregatorApp();
        var environment = await app.CreateEnvironmentAsync("prod");
        var key = await app.CreateClient().PostAsync($"/api/environments/{environment.Id}/age-keys", null, Ct);
        var recipient = (await key.Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct)).GetProperty("recipient").GetString()!;
        var response = await app.CreateClient().PostAsJsonAsync("/api/me/tokens", new { name = "git", readOnly = false, secrets = true }, Ct);
        var token = (await response.Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct)).GetProperty("token").GetString()!;
        await RunAsync(app, null, token, "login", "http://localhost", "--with-token");
        var repository = Directory.CreateTempSubdirectory("cf-git-").FullName;
        try
        {
            Git(repository, "init", "-q", "-b", "main");

            var refused = await RunInAsync(app, null, "", repository, null, null, "secrets", "init", "-e", "prod", "--recovery", "age1lggyhqrw2nlhcxprm67z43rta597azn8gknawjehu9d9dl0jq3yqqvfafg");
            var registered = await RunAsync(app, null, "", "recovery-key", "add", "backup", "age1lggyhqrw2nlhcxprm67z43rta597azn8gknawjehu9d9dl0jq3yqqvfafg");
            var init = await RunInAsync(app, null, "", repository, null, null, "secrets", "init", "-e", "prod");

            Assert.Equal(Cli.ExitCodes.Usage, refused.ExitCode);
            Assert.Contains("forest recovery-key add", refused.Error, StringComparison.Ordinal);
            Assert.True(registered.ExitCode == 0, registered.Error);
            Assert.True(init.ExitCode == 0, init.Error);
            Assert.Contains("recovery key backup", init.Error, StringComparison.Ordinal);
            Assert.Contains($"age: {recipient},age1lggyhqrw2nlhcxprm67z43rta597azn8gknawjehu9d9dl0jq3yqqvfafg", await File.ReadAllTextAsync(Path.Combine(repository, ".sops.yaml"), Ct));
            Assert.Contains(".env filter=forest diff=forest", await File.ReadAllTextAsync(Path.Combine(repository, ".gitattributes"), Ct));
            Assert.Contains("forest.context=localhost", Git(repository, "config", "--list"));
            Assert.Contains("secrets check --staged", await File.ReadAllTextAsync(Path.Combine(repository, ".git", "hooks", "pre-commit"), Ct));

            // git's side of the filter protocol: clean what git add stores, then smudge it back for checkout.
            var requests = new MemoryStream();
            var git = new Cli.Secrets.PktLineWriter(requests);
            await git.WriteTextListAsync(["git-filter-client", "version=2"], Ct);
            await git.WriteTextListAsync(["capability=clean", "capability=smudge"], Ct);
            await git.WriteTextListAsync(["command=clean", "pathname=app/.env"], Ct);
            await git.WriteContentAsync("TOKEN=s3cret\n"u8.ToArray(), Ct);
            requests.Position = 0;
            var responses = new MemoryStream();
            var filter = await RunInAsync(app, null, "", repository, requests, responses, "git", "filter-process");

            Assert.True(filter.ExitCode == 0, filter.Error);
            responses.Position = 0;
            var reader = new Cli.Secrets.PktLineReader(responses);
            await reader.ReadTextListAsync(Ct);
            await reader.ReadTextListAsync(Ct);
            Assert.Equal(["status=success"], await reader.ReadTextListAsync(Ct));
            var encrypted = await reader.ReadContentAsync(Ct);
            Assert.Contains($"recipient={recipient}", Encoding.UTF8.GetString(encrypted));

            var decrypted = await app.CreateClient().PostAsJsonAsync("/api/sops/decrypt", new { path = "app/.env", content = encrypted }, Ct);
            Assert.Equal("TOKEN=s3cret", Encoding.UTF8.GetString((await decrypted.Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct)).GetProperty("content").GetBytesFromBase64()));
        }
        finally
        {
            Directory.Delete(repository, recursive: true);
        }
    }

    [Fact]
    public async Task Secrets_rules_are_added_listed_and_removed_with_the_environment_keys()
    {
        const string Recovery = "age1lggyhqrw2nlhcxprm67z43rta597azn8gknawjehu9d9dl0jq3yqqvfafg";
        await using var app = new AggregatorApp();
        await app.CreateEnvironmentAsync("prod");
        var staging = await app.CreateEnvironmentAsync("staging");
        foreach (var environment in (await app.CreateClient().GetFromJsonAsync<JsonElement[]>("/api/environments", AggregatorApp.Json, Ct))!)
        {
            await app.CreateClient().PostAsync($"/api/environments/{environment.GetProperty("id").GetGuid()}/age-keys", null, Ct);
        }

        var stagingKey = (await app.CreateClient().GetFromJsonAsync<JsonElement[]>($"/api/environments/{staging.Id}/age-keys", AggregatorApp.Json, Ct))![0]
            .GetProperty("recipient").GetString()!;
        await RunAsync(app, null, await CreateTokenAsync(app), "login", "http://localhost", "--with-token");
        var repository = Directory.CreateTempSubdirectory("cf-git-").FullName;
        try
        {
            Git(repository, "init", "-q", "-b", "main");
            var registered = await RunAsync(app, null, "", "recovery-key", "add", "backup", Recovery, "--description", "in the safe");
            var init = await RunInAsync(app, null, "", repository, null, null, "secrets", "init", "-e", "prod");
            Assert.True(registered.ExitCode == 0, registered.Error);
            Assert.True(init.ExitCode == 0, init.Error);

            var added = await RunInAsync(app, null, "", repository, null, null, "secrets", "rule", "add", "stacks/staging/=staging");
            var listed = await RunInAsync(app, null, "", repository, null, null, "secrets", "rule", "list");

            Assert.True(added.ExitCode == 0, added.Error);
            Assert.Contains("rule 1 of 2, before (every other file)", added.Output + added.Error, StringComparison.Ordinal);
            var config = await File.ReadAllTextAsync(Path.Combine(repository, ".sops.yaml"), Ct);
            Assert.Contains($"  - path_regex: '^stacks/staging/'\n    age: {stagingKey},{Recovery}\n", config, StringComparison.Ordinal);
            Assert.True(config.IndexOf("staging", StringComparison.Ordinal) < config.IndexOf("environment prod", StringComparison.Ordinal));
            Assert.Matches(@"stacks/staging/\s+staging, recovery key backup\s+0", listed.Output);
            Assert.Matches(@"\(every other file\)\s+prod, recovery key backup\s+0", listed.Output);

            var removed = await RunInAsync(app, null, "", repository, null, null, "secrets", "rule", "remove", "stacks/staging/");

            Assert.True(removed.ExitCode == 0, removed.Error);
            Assert.DoesNotContain("staging", await File.ReadAllTextAsync(Path.Combine(repository, ".sops.yaml"), Ct), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(repository, recursive: true);
        }
    }

    [Fact]
    public async Task Secrets_init_writes_a_rule_per_stack_directory_and_access_and_sync_change_only_the_keys()
    {
        await using var app = new AggregatorApp();
        var client = app.CreateClient();
        app.Git.Snapshot = new GitSnapshot(
            CommitSha.Parse("0123456789abcdef0123456789abcdef01234567"),
            [
                new SourceFile(StackFilePath.Parse("r2/compose.yaml"), "services:\n  web:\n    image: nginx:1.27\n"u8.ToArray(), IsExecutable: false),
                new SourceFile(StackFilePath.Parse("l1/compose.yaml"), "services:\n  web:\n    image: nginx:1.27\n"u8.ToArray(), IsExecutable: false),
            ],
            []);
        var r2 = await app.CreateEnvironmentAsync("R2");
        var l1 = await app.CreateEnvironmentAsync("L1");
        var created = await client.PostAsJsonAsync("/api/repositories", new { name = "app", url = "https://git.example.com/org/app.git" }, Ct);
        var repositoryId = (await created.Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct)).GetProperty("id").GetGuid();
        async Task<Guid> StackAsync(Guid environmentId, string composePath)
        {
            var stack = await client.PostAsJsonAsync(
                $"/api/environments/{environmentId}/stacks", new { name = "app", repositoryId, branch = "main", composePath }, Ct);
            await HttpAssert.StatusAsync(HttpStatusCode.Created, stack);
            return (await stack.Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct)).GetProperty("id").GetGuid();
        }

        async Task<string> KeyAsync(Guid environmentId, Guid? stackId = null)
        {
            var key = await client.PostAsync($"/api/environments/{environmentId}/age-keys{(stackId is null ? "" : $"?stackId={stackId}")}", null, Ct);
            await HttpAssert.StatusAsync(HttpStatusCode.Created, key);
            return (await key.Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct)).GetProperty("recipient").GetString()!;
        }

        await StackAsync(r2.Id, "r2/compose.yaml");
        var l1Stack = await StackAsync(l1.Id, "l1/compose.yaml");
        var r2Key = await KeyAsync(r2.Id);
        var l1Key = await KeyAsync(l1.Id);
        var l1AppKey = await KeyAsync(l1.Id, l1Stack);
        await RunAsync(app, null, await CreateTokenAsync(app), "login", "http://localhost", "--with-token");
        var repository = Directory.CreateTempSubdirectory("cf-git-").FullName;
        try
        {
            Git(repository, "init", "-q", "-b", "main");
            Git(repository, "remote", "add", "origin", "ssh://git@git.example.com:2226/org/app");
            string Config() => File.ReadAllText(Path.Combine(repository, ".sops.yaml"));

            var init = await RunInAsync(app, null, "", repository, null, null, "secrets", "init");

            Assert.True(init.ExitCode == 0, init.Error);
            Assert.Contains($"  # environment R2\n  - path_regex: '^r2/'\n    age: {r2Key}\n", Config(), StringComparison.Ordinal);
            Assert.Contains($"  # environment L1/app\n  - path_regex: '^l1/'\n    age: {l1AppKey}\n", Config(), StringComparison.Ordinal);

            var protect = await RunInAsync(app, null, "", repository, null, null, "secrets", "protect", "shared/db.env", "--for", "L1");
            var conflict = await RunInAsync(app, null, "", repository, null, null, "secrets", "protect", "r2/app.env", "--for", "L1");

            Assert.True(protect.ExitCode == 0, protect.Error);
            Assert.Contains($"  - path_regex: '^shared/'\n    age: {l1Key}\n", Config(), StringComparison.Ordinal);
            Assert.Equal(2, conflict.ExitCode);
            Assert.Contains("forest secrets access set r2/ --for L1", conflict.Error, StringComparison.Ordinal);

            var set = await RunInAsync(app, null, "", repository, null, null, "secrets", "access", "set", "l1", "--for", "L1", "--encrypted-regex", "^(password)$");
            var listed = await RunInAsync(app, null, "", repository, null, null, "secrets", "access");

            Assert.True(set.ExitCode == 0, set.Error);
            Assert.Contains($"  # environment L1\n  - path_regex: '^l1/'\n    age: {l1Key}\n    encrypted_regex: '^(password)$'\n", Config(), StringComparison.Ordinal);
            Assert.Contains("l1/ is for L1, but L1/app deploy from it: forest secrets access set l1/ --for L1/app", (await RunInAsync(app, null, "", repository, null, null, "secrets", "sync")).Error, StringComparison.Ordinal);
            Assert.Matches(@"l1/\s+L1\s+0\s+encrypted_regex \^\(password\)\$", listed.Output);

            var rotatedKey = await KeyAsync(r2.Id);
            var check = await RunInAsync(app, null, "", repository, null, null, "secrets", "sync", "--check");

            Assert.NotEqual(0, check.ExitCode);
            Assert.Contains("r2/: newer key(s) of R2.", check.Error, StringComparison.Ordinal);
            Assert.DoesNotContain(rotatedKey, Config(), StringComparison.Ordinal);

            var sync = await RunInAsync(app, null, "", repository, null, null, "secrets", "sync");

            Assert.True(sync.ExitCode == 0, sync.Error);
            Assert.Contains($"  - path_regex: '^r2/'\n    age: {rotatedKey}\n", Config(), StringComparison.Ordinal);
            Assert.Contains("encrypted_regex: '^(password)$'", Config(), StringComparison.Ordinal);
            Assert.Equal(0, (await RunInAsync(app, null, "", repository, null, null, "secrets", "sync", "--check")).ExitCode);
        }
        finally
        {
            Directory.Delete(repository, recursive: true);
        }
    }

    private static string Git(string directory, params string[] args)
    {
        var startInfo = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = System.Diagnostics.Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, process.StandardError.ReadToEnd());
        return output;
    }

    private sealed class FixedKey : ISshKeyGenerator
    {
        public Task<GeneratedSshKey> GenerateAsync(string comment, CancellationToken cancellationToken) =>
            Task.FromResult(new GeneratedSshKey(
                "-----BEGIN OPENSSH PRIVATE KEY-----stub",
                "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAINX3MltKY5wuuud0d6OKbOIYmZfhVtfR7HGKjMX7b8BU container-forest"));
    }

    private sealed class FixedSignature : IKeyOwnershipSigner
    {
        public const string Signature = "-----BEGIN SSH SIGNATURE-----\nstub\n-----END SSH SIGNATURE-----\n";

        public Task<string> SignAsync(string privateKey, string token, CancellationToken cancellationToken) => Task.FromResult(Signature);
    }

    private Task<CliResult> RunAsync(AggregatorApp app, IBrowser? browser, string input, params string[] args) =>
        RunInAsync(app, browser, input, null, null, null, args);

    /// <summary>Runs the CLI in a directory (a git work tree), with byte streams for the git filter protocol.</summary>
    private async Task<CliResult> RunInAsync(
        AggregatorApp app, IBrowser? browser, string input, string? workingDirectory, Stream? stdin, Stream? stdout, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var host = new CliHost(
            output,
            error,
            new StringReader(input),
            _ => null,
            new ConfigStore(configDirectory),
            new ForestApiFactory(() => app.Server.CreateHandler()),
            browser ?? new ApprovingBrowser(app),
            TimeProvider.System,
            standardInput: stdin,
            standardOutput: stdout,
            workingDirectory: workingDirectory);
        var code = await ForestCli.Build(host).Parse(args).InvokeAsync(new InvocationConfiguration { Output = output, Error = error }, Ct);
        return new CliResult(code, output.ToString(), error.ToString());
    }

    private static async Task<string> CreateTokenAsync(AggregatorApp app, bool readOnly = false)
    {
        var response = await app.CreateClient().PostAsJsonAsync("/api/me/tokens", new { name = "cli", readOnly }, Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Created, response);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct)).GetProperty("token").GetString()!;
    }

    private static async Task CreateStackAsync(AggregatorApp app, FakeAgent agent)
    {
        app.Git.Snapshot = new GitSnapshot(
            CommitSha.Parse("0123456789abcdef0123456789abcdef01234567"),
            [new SourceFile(StackFilePath.Parse("compose.yaml"), Encoding.UTF8.GetBytes("services:\n  web:\n    image: nginx:1.27\n"), IsExecutable: false)],
            []);
        var client = app.CreateClient();
        var repository = await client.PostAsJsonAsync("/api/repositories", new { name = "infra", url = "https://git.example.com/infra.git" }, Ct);
        var repositoryId = (await repository.Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct)).GetProperty("id").GetGuid();
        var stack = await client.PostAsJsonAsync(
            $"/api/environments/{agent.EnvironmentId}/stacks",
            new { name = "web", repositoryId, branch = "main", composePath = "compose.yaml" },
            Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Created, stack);
    }

    private sealed record CliResult(int ExitCode, string Output, string Error);

    /// <summary>The person in the browser: approves the login in the panel, then the panel sends the browser back to the CLI.</summary>
    private sealed class ApprovingBrowser(AggregatorApp app) : IBrowser
    {
        public bool TryOpen(Uri page)
        {
            var query = page.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
            _ = Task.Run(async () =>
            {
                var approve = await app.CreateClient().PostAsJsonAsync(
                    $"/api/cli/authorizations/{query["code"]}/approve", new { name = "forest test", readOnly = false });
                approve.EnsureSuccessStatusCode();
                using var loopback = new HttpClient();
                await loopback.GetAsync($"http://127.0.0.1:{query["port"]}/done?result=approved");
            });
            return true;
        }
    }
}
