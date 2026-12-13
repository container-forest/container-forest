using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace ContainerForest.Cli.Updates;

/// <summary>
/// Downloads a release's <c>forest</c> for this platform and installs it over the running one (ADR-0029): the release
/// from GitHub, <c>SHA256SUMS</c> checked against the built-in key, the binary against <c>SHA256SUMS</c>, then the new
/// binary has to report the release's version before it replaces the old one.
/// </summary>
/// <param name="http">For GitHub's API and the downloads; tests pass a fake handler.</param>
/// <param name="executablePath">The running binary; null when the process doesn't know it.</param>
/// <param name="trustedKeys">PEM public keys <c>SHA256SUMS.sig</c> may be signed with.</param>
/// <param name="runVersion">Runs a binary with <c>--version</c> and returns what it printed; tests replace it.</param>
public sealed class CliUpdater(
    HttpClient http,
    string? executablePath,
    string? githubToken,
    IReadOnlyList<string>? trustedKeys = null,
    string repository = CliUpdater.DefaultRepository,
    Func<string, CancellationToken, Task<string>>? runVersion = null)
{
    public const string DefaultRepository = "container-forest/container-forest";

    /// <summary>A binary larger than this is not a forest; the download stops.</summary>
    private const long MaxBinarySize = 256L * 1024 * 1024;

    private const long MaxSumsSize = 64 * 1024;

    private readonly GitHubReleases releases = new(http, repository, githubToken);

    public string Repository => repository;

    public static CliUpdater ForProcess(Func<string, string?> getVariable)
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"forest/{CliVersion.Current}");
        return new CliUpdater(client, Environment.ProcessPath, getVariable("GITHUB_TOKEN"));
    }

    /// <exception cref="CliException">The process doesn't know where its binary is.</exception>
    internal CliInstallation Installation => new(
        executablePath is { Length: > 0 } path ? path : throw new CliException("Can't tell where this forest binary is."));

    internal Task<CliRelease> GetLatestAsync(CancellationToken cancellationToken) => releases.GetLatestAsync(cancellationToken);

    internal Task<CliRelease> GetReleaseAsync(Version version, CancellationToken cancellationToken) => releases.GetAsync(version, cancellationToken);

    /// <summary>Downloads, checks and installs the release's binary for this platform.</summary>
    /// <exception cref="CliException">Something didn't check out; the installed binary is then unchanged.</exception>
    internal async Task InstallAsync(CliRelease release, CancellationToken cancellationToken)
    {
        var installation = Installation;
        if (installation.Refusal() is { } refusal)
        {
            throw new CliException($"Can't update: {refusal}");
        }

        var assetName = CliInstallation.AssetName()
            ?? throw new CliException("No release has a forest binary for this platform; build it from source.");
        var expectedHash = await TrustedHashAsync(release, assetName, cancellationToken);
        var asset = release.Assets.GetValueOrDefault(assetName)
            ?? throw new CliException($"Release {release.Tag} has no {assetName}.");
        if (asset.Size > MaxBinarySize)
        {
            throw new CliException($"{assetName} of {release.Tag} is {asset.Size} bytes, too large for a forest binary.");
        }

        string downloadPath;
        var replaced = false;
        await using (var file = installation.CreateDownload(out downloadPath))
        {
            try
            {
                var hash = await DownloadAsync(asset.Url, file, MaxBinarySize, cancellationToken);
                if (!string.Equals(hash, expectedHash, StringComparison.Ordinal))
                {
                    throw new CliException($"{assetName} of {release.Tag} doesn't match its SHA256SUMS; nothing was changed.");
                }
            }
            catch
            {
                await file.DisposeAsync();
                File.Delete(downloadPath);
                throw;
            }
        }

        try
        {
            installation.MakeExecutable(downloadPath);
            var reported = await ReportedVersionAsync(downloadPath, cancellationToken);
            if (reported != release.Version)
            {
                throw new CliException(
                    $"The downloaded forest reports version {reported?.ToString(3) ?? "nothing"}, not {release.Version.ToString(3)}; nothing was changed.");
            }

            installation.Replace(downloadPath);
            replaced = true;
        }
        finally
        {
            if (!replaced)
            {
                File.Delete(downloadPath);
            }
        }
    }

    /// <summary>The version a binary on disk reports, e.g. the previous one before a rollback; null if it doesn't run.</summary>
    internal async Task<Version?> ReportedVersionAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var printed = await (runVersion ?? RunVersionAsync)(path, cancellationToken);
            return CliVersion.Parse(printed.Trim().Split('+')[0]);
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or InvalidOperationException or TimeoutException)
        {
            return null;
        }
    }

    // SHA256SUMS is trusted only with a valid signature by a built-in key: GitHub alone doesn't vouch for the files.
    private async Task<string> TrustedHashAsync(CliRelease release, string assetName, CancellationToken cancellationToken)
    {
        if (release.Assets.GetValueOrDefault("SHA256SUMS") is not { } sumsAsset
            || release.Assets.GetValueOrDefault("SHA256SUMS.sig") is not { } signatureAsset)
        {
            throw new CliException(
                $"Release {release.Tag} isn't signed (no SHA256SUMS.sig), so forest can't install it; releases before the signing can only be downloaded by hand.");
        }

        var sums = await DownloadBytesAsync(sumsAsset.Url, cancellationToken);
        var signature = await DownloadBytesAsync(signatureAsset.Url, cancellationToken);
        if (!ReleaseSignature.Verify(sums, signature, trustedKeys ?? ReleaseSignature.BuiltInKeys))
        {
            throw new CliException($"The signature of SHA256SUMS in {release.Tag} doesn't check out; nothing was changed.");
        }

        return ReleaseSignature.HashOf(Encoding.UTF8.GetString(sums), assetName)
            ?? throw new CliException($"SHA256SUMS of {release.Tag} doesn't list {assetName}.");
    }

    private async Task<byte[]> DownloadBytesAsync(Uri url, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await DownloadAsync(url, buffer, MaxSumsSize, cancellationToken);
        return buffer.ToArray();
    }

    /// <returns>The SHA-256 of what was written, in lowercase hex.</returns>
    private async Task<string> DownloadAsync(Uri url, Stream destination, long maxSize, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new CliException($"Downloading {url} failed: {(int)response.StatusCode} {response.ReasonPhrase}.");
        }

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var chunk = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(chunk, cancellationToken)) > 0)
        {
            total += read;
            if (total > maxSize)
            {
                throw new CliException($"{url} is larger than expected; the download was stopped.");
            }

            hash.AppendData(chunk, 0, read);
            await destination.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static async Task<string> RunVersionAsync(string path, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(path)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("--version");
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"{path} could not be started.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            _ = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode == 0 ? await output : "";
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            process.Kill();
            throw new TimeoutException($"{path} --version didn't finish.");
        }
    }
}
