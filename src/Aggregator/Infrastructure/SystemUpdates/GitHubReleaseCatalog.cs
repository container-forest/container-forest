using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using ContainerForest.Aggregator.Application.SystemUpdates;
using Microsoft.Extensions.Logging;

namespace ContainerForest.Aggregator.Infrastructure.SystemUpdates;

/// <summary>
/// Reads what can be installed from the project's GitHub repository, without a token: the releases, and the newest
/// commit of main whose Images workflow succeeded (only those commits have images). Answers are kept a few minutes,
/// since GitHub allows 60 anonymous requests an hour.
/// </summary>
internal sealed partial class GitHubReleaseCatalog : IReleaseCatalog, IDisposable
{
    public const string ImagesWorkflow = "images.yml";
    public static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(5);
    private const int MaxResponseBytes = 4 * 1024 * 1024;
    private const int MaxNotesLength = 4000;
    private const int MaxChanges = 30;

    private readonly HttpClient http;
    private readonly SystemUpdateOptions options;
    private readonly TimeProvider time;
    private readonly ILogger<GitHubReleaseCatalog> logger;
    private readonly SemaphoreSlim cacheLock = new(1, 1);
    private readonly Dictionary<string, (ReleaseList List, DateTimeOffset At)> cache = [];

    public GitHubReleaseCatalog(SystemUpdateOptions options, TimeProvider time, ILogger<GitHubReleaseCatalog> logger)
        : this(new SocketsHttpHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 3 }, options, time, logger)
    {
    }

    /// <summary>For tests: any handler, e.g. one that answers without a network.</summary>
    internal GitHubReleaseCatalog(HttpMessageHandler handler, SystemUpdateOptions options, TimeProvider time, ILogger<GitHubReleaseCatalog> logger)
    {
        http = new HttpClient(handler) { BaseAddress = new Uri(options.GitHubApiUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("container-forest");
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        this.options = options;
        this.time = time;
        this.logger = logger;
    }

    public void Dispose()
    {
        http.Dispose();
        cacheLock.Dispose();
    }

    public async Task<ReleaseList> GetAsync(string? fromRevision, CancellationToken cancellationToken)
    {
        var key = fromRevision ?? "";
        await cacheLock.WaitAsync(cancellationToken);
        try
        {
            if (cache.TryGetValue(key, out var cached) && time.GetUtcNow() - cached.At < CacheFor)
            {
                return cached.List;
            }

            var list = await FetchAsync(fromRevision, cancellationToken);
            if (list.Problem is null)
            {
                cache[key] = (list, time.GetUtcNow());
            }

            return list;
        }
        finally
        {
            cacheLock.Release();
        }
    }

    private async Task<ReleaseList> FetchAsync(string? fromRevision, CancellationToken cancellationToken)
    {
        var problems = new List<string>();
        var releases = await TryAsync(ReadReleasesAsync, "releases", problems, cancellationToken) ?? [];
        var main = await TryAsync(ReadMainAsync, "builds of main", problems, cancellationToken);
        IReadOnlyList<CommitSummary> changes = [];
        var total = 0;
        if (main is not null && fromRevision is not null && CommitPattern().IsMatch(fromRevision) && fromRevision != main.Commit)
        {
            var compared = await TryAsync(ct => CompareAsync(fromRevision, main.Commit, ct), "the changes on main", problems, cancellationToken);
            if (compared is not null)
            {
                (changes, total) = (compared.Commits, compared.Total);
            }
        }

        return new ReleaseList(main, releases, changes, total, problems.Count == 0 ? null : string.Join(" ", problems));
    }

    private async Task<T?> TryAsync<T>(Func<CancellationToken, Task<T>> read, string what, List<string> problems, CancellationToken cancellationToken)
    {
        try
        {
            return await read(cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or TaskCanceledException or InvalidOperationException
            && !cancellationToken.IsCancellationRequested)
        {
            LogReadFailed(exception, what);
            problems.Add($"Could not read the {what} from GitHub ({exception.Message}).");
            return default;
        }
    }

    private async Task<IReadOnlyList<ReleaseInfo>> ReadReleasesAsync(CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync($"repos/{options.Repository}/releases?per_page=20", cancellationToken);
        var releases = new List<ReleaseInfo>();
        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (Bool(release, "draft"))
            {
                continue;
            }

            var tag = String(release, "tag_name") ?? "";
            var version = tag.StartsWith('v') ? tag[1..] : tag;
            if (!VersionPattern().IsMatch(version))
            {
                continue;
            }

            var notes = String(release, "body");
            releases.Add(new ReleaseInfo(
                version,
                String(release, "name") is { Length: > 0 } name ? name : version,
                Date(release, "published_at"),
                Bool(release, "prerelease"),
                notes is { Length: > MaxNotesLength } ? notes[..MaxNotesLength] + "…" : notes,
                String(release, "html_url") ?? ""));
        }

        return releases;
    }

    private async Task<MainBuild?> ReadMainAsync(CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync(
            $"repos/{options.Repository}/actions/workflows/{ImagesWorkflow}/runs?branch=main&event=push&status=success&per_page=1", cancellationToken);
        if (!document.RootElement.TryGetProperty("workflow_runs", out var runs) || runs.GetArrayLength() == 0)
        {
            return null;
        }

        var run = runs[0];
        var commit = String(run, "head_sha");
        if (commit is null || !CommitPattern().IsMatch(commit))
        {
            return null;
        }

        var head = run.TryGetProperty("head_commit", out var value) && value.ValueKind == JsonValueKind.Object ? value : default;
        return new MainBuild(
            commit,
            head.ValueKind == JsonValueKind.Object ? Date(head, "timestamp") : null,
            head.ValueKind == JsonValueKind.Object ? Subject(String(head, "message")) : "");
    }

    private async Task<Comparison> CompareAsync(string from, string to, CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync($"repos/{options.Repository}/compare/{from}...{to}", cancellationToken);
        var total = document.RootElement.TryGetProperty("total_commits", out var count) && count.TryGetInt32(out var n) ? n : 0;
        var commits = new List<CommitSummary>();
        if (document.RootElement.TryGetProperty("commits", out var list))
        {
            // Oldest first: the newest are at the end.
            foreach (var commit in list.EnumerateArray().Reverse().Take(MaxChanges))
            {
                var message = commit.TryGetProperty("commit", out var details) ? String(details, "message") : null;
                commits.Add(new CommitSummary(String(commit, "sha") ?? "", Subject(message)));
            }
        }

        return new Comparison(commits, total);
    }

    private async Task<JsonDocument> GetJsonAsync(string path, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"HTTP {(int)response.StatusCode}");
        }

        if (response.Content.Headers.ContentLength > MaxResponseBytes)
        {
            throw new InvalidOperationException("the answer is too large");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var limited = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (limited.Length + read > MaxResponseBytes)
            {
                throw new InvalidOperationException("the answer is too large");
            }

            limited.Write(buffer, 0, read);
        }

        limited.Position = 0;
        return await JsonDocument.ParseAsync(limited, cancellationToken: cancellationToken);
    }

    private static string Subject(string? message)
    {
        var line = (message ?? "").Split('\n', 2)[0].Trim();
        return line.Length > 200 ? line[..200] : line;
    }

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static DateTimeOffset? Date(JsonElement element, string name) =>
        String(element, name) is { } text && DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var date) ? date : null;

    private sealed record Comparison(IReadOnlyList<CommitSummary> Commits, int Total);

    [GeneratedRegex(@"^\d+\.\d+\.\d+\z")]
    private static partial Regex VersionPattern();

    [GeneratedRegex(@"^[0-9a-f]{40}\z")]
    private static partial Regex CommitPattern();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read the {What} from GitHub")]
    private partial void LogReadFailed(Exception exception, string what);
}
