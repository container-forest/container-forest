using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ContainerForest.Cli.Updates;

/// <summary>A published release of the system and the files attached to it (ADR-0029).</summary>
internal sealed record CliRelease(string Tag, Version Version, IReadOnlyDictionary<string, CliReleaseAsset> Assets);

internal sealed record CliReleaseAsset(string Name, Uri Url, long Size);

/// <summary>
/// The project's releases from GitHub's API, without a token (the repository is public). <c>GITHUB_TOKEN</c>, when set,
/// goes only to api.github.com, for the higher rate limit; downloads never carry it.
/// </summary>
internal sealed class GitHubReleases(HttpClient http, string repository, string? token)
{
    private static readonly Uri ApiBase = new("https://api.github.com/");

    /// <summary>The newest release that is neither a draft nor a pre-release.</summary>
    public Task<CliRelease> GetLatestAsync(CancellationToken cancellationToken) =>
        GetAsync($"repos/{repository}/releases/latest", "There is no release yet", cancellationToken);

    /// <param name="version">"0.24.0" or "v0.24.0".</param>
    public Task<CliRelease> GetAsync(Version version, CancellationToken cancellationToken) =>
        GetAsync($"repos/{repository}/releases/tags/{CliVersion.Tag(version)}", $"There is no release {CliVersion.Tag(version)}", cancellationToken);

    private async Task<CliRelease> GetAsync(string path, string notFound, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(ApiBase, path));
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        if (!string.IsNullOrEmpty(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new CliException($"{notFound} in github.com/{repository}.");
        }

        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            throw new CliException(
                "GitHub refused the request, probably its rate limit for requests without a token. Try later, or set GITHUB_TOKEN.");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new CliException($"GitHub answered {(int)response.StatusCode} {response.ReasonPhrase} for the release.");
        }

        GitHubReleaseJson? json;
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            json = await JsonSerializer.DeserializeAsync(stream, GitHubJsonContext.Default.GitHubReleaseJson, cancellationToken);
        }
        catch (JsonException exception)
        {
            throw new CliException($"GitHub's answer about the release is not valid JSON: {exception.Message}");
        }

        if (json?.TagName is not { } tag || CliVersion.Parse(tag) is not { } version)
        {
            throw new CliException($"GitHub's release has no version tag of the form vX.Y.Z ('{json?.TagName}').");
        }

        var assets = new Dictionary<string, CliReleaseAsset>(StringComparer.Ordinal);
        foreach (var asset in json.Assets ?? [])
        {
            if (asset.Name is { Length: > 0 } name && Uri.TryCreate(asset.BrowserDownloadUrl, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps)
            {
                assets[name] = new CliReleaseAsset(name, url, asset.Size);
            }
        }

        return new CliRelease(tag, version, assets);
    }
}

internal sealed class GitHubReleaseJson
{
    public string? TagName { get; set; }

    public List<GitHubAssetJson>? Assets { get; set; }
}

internal sealed class GitHubAssetJson
{
    public string? Name { get; set; }

    public string? BrowserDownloadUrl { get; set; }

    public long Size { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(GitHubReleaseJson))]
internal sealed partial class GitHubJsonContext : JsonSerializerContext;
