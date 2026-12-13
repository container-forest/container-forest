using System.CommandLine;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using ContainerForest.Cli.Api;
using ContainerForest.Cli.Commands;
using ContainerForest.Cli.Configuration;
using ContainerForest.Cli.Login;
using ContainerForest.Cli.Updates;

namespace ContainerForest.Cli.Tests.Updates;

public sealed class CliUpdaterTests : IDisposable
{
    private const string Repository = "container-forest/container-forest";

    // The running CLI's own version: the release PR bumps it, so tests never name it.
    private static readonly string Current = CliVersion.Current;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string directory = Directory.CreateTempSubdirectory("forest-update-").FullName;
    private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly FakeGitHub github = new();
    private readonly string assetName = CliInstallation.AssetName()!;

    public CliUpdaterTests()
    {
        File.WriteAllText(ExecutablePath, Current);
        github.Publish("v9.0.0", BinaryFor("9.0.0"), key, assetName);
    }

    private string ExecutablePath => Path.Combine(directory, OperatingSystem.IsWindows() ? "forest.exe" : "forest");

    private string PreviousPath => Path.Combine(directory, OperatingSystem.IsWindows() ? "forest.prev.exe" : "forest.prev");

    public void Dispose()
    {
        key.Dispose();
        Directory.Delete(directory, recursive: true);
    }

    // The fake "binary" is its version: running it with --version prints its content.
    private static byte[] BinaryFor(string version) => Encoding.UTF8.GetBytes(version + "+0123456789abcdef");

    private CliUpdater Updater(string? path = null, string? token = null) => new(
        new HttpClient(github),
        path ?? ExecutablePath,
        token,
        [key.ExportSubjectPublicKeyInfoPem()],
        Repository,
        // Like the real binary: it crashes, printing nothing, when its file name without the extension is empty.
        (file, _) => Task.FromResult(string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(file)) ? "" : File.ReadAllText(file)));

    [Fact]
    public async Task Installs_the_latest_release_and_keeps_the_previous_binary()
    {
        var updater = Updater();

        await updater.InstallAsync(await updater.GetLatestAsync(Ct), Ct);

        Assert.Equal(BinaryFor("9.0.0"), File.ReadAllBytes(ExecutablePath));
        Assert.Equal(Current, File.ReadAllText(PreviousPath));
        Assert.Equal(["forest", "forest.prev"], Files());
    }

    [Fact]
    public async Task Keeps_the_executable_bit()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.SetUnixFileMode(ExecutablePath, (UnixFileMode)0b111_101_101);
        var updater = Updater();

        await updater.InstallAsync(await updater.GetLatestAsync(Ct), Ct);

        Assert.Equal((UnixFileMode)0b111_101_101, File.GetUnixFileMode(ExecutablePath));
    }

    [Fact]
    public async Task Refuses_a_binary_that_does_not_match_its_checksum()
    {
        github.Files[assetName] = BinaryFor("6.6.6");
        var updater = Updater();

        var error = await Assert.ThrowsAsync<CliException>(async () => await updater.InstallAsync(await updater.GetLatestAsync(Ct), Ct));

        Assert.Contains("doesn't match its SHA256SUMS", error.Message);
        AssertUnchanged();
    }

    [Fact]
    public async Task Refuses_checksums_signed_by_another_key()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        github.Publish("v9.0.0", BinaryFor("9.0.0"), other, assetName);
        var updater = Updater();

        var error = await Assert.ThrowsAsync<CliException>(async () => await updater.InstallAsync(await updater.GetLatestAsync(Ct), Ct));

        Assert.Contains("signature", error.Message);
        AssertUnchanged();
    }

    [Fact]
    public async Task Refuses_an_unsigned_release()
    {
        github.Files.Remove("SHA256SUMS.sig");
        var updater = Updater();

        var error = await Assert.ThrowsAsync<CliException>(async () => await updater.InstallAsync(await updater.GetLatestAsync(Ct), Ct));

        Assert.Contains("isn't signed", error.Message);
        AssertUnchanged();
    }

    [Fact]
    public async Task Refuses_a_binary_that_reports_another_version()
    {
        github.Publish("v9.0.0", BinaryFor("8.0.0"), key, assetName);
        var updater = Updater();

        var error = await Assert.ThrowsAsync<CliException>(async () => await updater.InstallAsync(await updater.GetLatestAsync(Ct), Ct));

        Assert.Contains("reports version 8.0.0", error.Message);
        AssertUnchanged();
    }

    [Fact]
    public async Task Refuses_to_replace_a_binary_from_nix()
    {
        var updater = Updater(path: "/nix/store/abc-forest-0.23.2/bin/forest");

        var error = await Assert.ThrowsAsync<CliException>(async () => await updater.InstallAsync(await updater.GetLatestAsync(Ct), Ct));

        Assert.Contains("Nix", error.Message);
    }

    [Fact]
    public async Task Refuses_to_replace_something_that_is_not_a_forest_binary()
    {
        var updater = Updater(path: Path.Combine(directory, "dotnet"));

        var error = await Assert.ThrowsAsync<CliException>(async () => await updater.InstallAsync(await updater.GetLatestAsync(Ct), Ct));

        Assert.Contains("isn't a release binary", error.Message);
    }

    [Fact]
    public async Task Rollback_puts_the_previous_binary_back()
    {
        var updater = Updater();
        await updater.InstallAsync(await updater.GetLatestAsync(Ct), Ct);

        updater.Installation.RollBack();

        Assert.Equal(Current, File.ReadAllText(ExecutablePath));
        Assert.False(File.Exists(PreviousPath));
    }

    [Fact]
    public void Rollback_without_a_previous_binary_fails()
    {
        var error = Assert.Throws<CliException>(() => Updater().Installation.RollBack());

        Assert.Contains("no previous forest", error.Message);
    }

    [Fact]
    public async Task The_github_token_goes_only_to_the_api()
    {
        var updater = Updater(token: "ghp_test");

        await updater.InstallAsync(await updater.GetLatestAsync(Ct), Ct);

        Assert.All(github.Requests, r => Assert.Equal(r.Uri.Host == "api.github.com", r.Authorization == "Bearer ghp_test"));
    }

    [Fact]
    public async Task A_missing_release_is_reported()
    {
        var error = await Assert.ThrowsAsync<CliException>(() => Updater().GetReleaseAsync(new Version(1, 2, 3), Ct));

        Assert.Contains("no release v1.2.3", error.Message);
    }

    [Fact]
    public async Task Check_reports_the_latest_release_as_json()
    {
        var (code, output, _) = await RunAsync("cli", "update", "--check", "-o", "json");

        Assert.Equal(0, code);
        Assert.Equal($$"""{"current":"{{Current}}","target":"9.0.0","updateAvailable":true,"server":null}""", output.Trim());
        AssertUnchanged();
    }

    [Fact]
    public async Task Update_installs_and_says_how_to_go_back()
    {
        var (code, output, _) = await RunAsync("cli", "update");

        Assert.Equal(0, code);
        Assert.Contains($"{Current} → 9.0.0", output);
        Assert.Contains("--rollback", output);
        Assert.Equal(BinaryFor("9.0.0"), File.ReadAllBytes(ExecutablePath));
    }

    [Fact]
    public async Task Update_does_nothing_when_the_latest_release_is_installed()
    {
        github.Publish($"v{Current}", BinaryFor(Current), key, assetName);

        var (code, output, _) = await RunAsync("cli", "update");

        Assert.Equal(0, code);
        Assert.Contains("up to date", output);
        AssertUnchanged();
    }

    [Fact]
    public async Task Update_to_an_older_release_downgrades()
    {
        github.Publish("v0.0.1", BinaryFor("0.0.1"), key, assetName);

        var (code, _, _) = await RunAsync("cli", "update", "--to", "0.0.1");

        Assert.Equal(0, code);
        Assert.Equal(BinaryFor("0.0.1"), File.ReadAllBytes(ExecutablePath));
    }

    [Fact]
    public async Task Update_then_rollback_through_the_commands()
    {
        await RunAsync("cli", "update");

        var (code, output, _) = await RunAsync("cli", "update", "--rollback");

        Assert.Equal(0, code);
        Assert.Contains($"→ {Current} (", output);
        Assert.Equal(Current, File.ReadAllText(ExecutablePath));
    }

    [Theory]
    [InlineData("0.24.0", "0.24.0")]
    [InlineData("v0.24.0", "0.24.0")]
    [InlineData("1.2", null)]
    [InlineData("1.2.3.4", null)]
    [InlineData("v", null)]
    [InlineData("latest", null)]
    public void Parses_release_versions(string text, string? expected) =>
        Assert.Equal(expected, CliVersion.Parse(text)?.ToString(3));

    [Fact]
    public void Finds_a_file_in_sha256sums()
    {
        var hash = new string('a', 64);
        var sums = $"{new string('b', 64)}  forest-linux-x64\n{hash}  forest-linux-arm64\n";

        Assert.Equal(hash, ReleaseSignature.HashOf(sums, "forest-linux-arm64"));
        Assert.Null(ReleaseSignature.HashOf(sums, "forest-osx-arm64"));
    }

    [Fact]
    public void The_built_in_key_is_a_p256_public_key()
    {
        using var builtIn = ECDsa.Create();
        builtIn.ImportFromPem(Assert.Single(ReleaseSignature.BuiltInKeys));

        Assert.Equal(256, builtIn.KeySize);
    }

    private async Task<(int Code, string Output, string Error)> RunAsync(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var host = new CliHost(
            output,
            error,
            TextReader.Null,
            _ => null,
            new ConfigStore(Path.Combine(directory, ".config")),
            new ForestApiFactory(),
            new NoBrowser(),
            TimeProvider.System,
            updater: Updater());
        var code = await ForestCli.Build(host).Parse(args).InvokeAsync(new InvocationConfiguration { Output = output, Error = error }, Ct);
        return (code, output.ToString(), error.ToString());
    }

    private List<string> Files() =>
        Directory.GetFiles(directory).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList()!;

    private void AssertUnchanged()
    {
        Assert.Equal(Current, File.ReadAllText(ExecutablePath));
        Assert.Equal(["forest"], Files());
    }

    private sealed class NoBrowser : IBrowser
    {
        public bool TryOpen(Uri page) => false;
    }

    /// <summary>GitHub's releases API and its downloads, for one release at a time.</summary>
    private sealed class FakeGitHub : HttpMessageHandler
    {
        private string tag = "";

        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

        public List<(Uri Uri, string? Authorization)> Requests { get; } = [];

        public void Publish(string releaseTag, byte[] binary, ECDsa signer, string name)
        {
            tag = releaseTag;
            Files.Clear();
            Files[name] = binary;
            var sums = Encoding.UTF8.GetBytes($"{Convert.ToHexStringLower(SHA256.HashData(binary))}  {name}\n");
            Files["SHA256SUMS"] = sums;
            Files["SHA256SUMS.sig"] = signer.SignData(sums, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Requests.Add((uri, request.Headers.Authorization?.ToString()));
            var path = uri.AbsolutePath;
            if (uri.Host == "api.github.com" && (path == $"/repos/{Repository}/releases/latest" || path == $"/repos/{Repository}/releases/tags/{tag}"))
            {
                var assets = string.Join(',', Files.Select(f =>
                    $$"""{"name":"{{f.Key}}","browser_download_url":"https://github.com/{{Repository}}/releases/download/{{tag}}/{{f.Key}}","size":{{f.Value.Length}}}"""));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""{"tag_name":"{{tag}}","draft":false,"assets":[{{assets}}]}"""),
                });
            }

            var prefix = $"/{Repository}/releases/download/{tag}/";
            if (uri.Host == "github.com" && path.StartsWith(prefix, StringComparison.Ordinal) && Files.TryGetValue(path[prefix.Length..], out var file))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(file) });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
