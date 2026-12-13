using System.Net;
using System.Text;
using ContainerForest.Aggregator.Application.SystemUpdates;
using ContainerForest.Aggregator.Infrastructure.SystemUpdates;
using Microsoft.Extensions.Logging.Abstractions;

namespace ContainerForest.Aggregator.Infrastructure.Tests.SystemUpdates;

public sealed class GitHubReleaseCatalogTests
{
    private const string Running = "1111111111111111111111111111111111111111";
    private const string Head = "2222222222222222222222222222222222222222";

    private readonly FakeGitHub github = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Reads_releases_the_newest_built_main_and_what_main_adds()
    {
        github.Routes["/repos/container-forest/container-forest/releases?per_page=20"] = """
            [
              {"tag_name": "v0.9.0", "name": "0.9.0", "published_at": "2026-12-01T10:00:00Z", "prerelease": false, "draft": false,
               "body": "Self-update", "html_url": "https://github.com/x/releases/v0.9.0"},
              {"tag_name": "v1.0.0", "name": "", "draft": true},
              {"tag_name": "nightly", "name": "nightly", "draft": false}
            ]
            """;
        github.Routes["/repos/container-forest/container-forest/actions/workflows/images.yml/runs?branch=main&event=push&status=success&per_page=1"] = $$$"""
            {"workflow_runs": [{"head_sha": "{{{Head}}}", "head_commit": {"message": "feat: wizard\n\nbody", "timestamp": "2026-12-09T09:00:00Z"}}]}
            """;
        github.Routes[$"/repos/container-forest/container-forest/compare/{Running}...{Head}"] = """
            {"total_commits": 2, "commits": [
              {"sha": "a1", "commit": {"message": "fix: older"}},
              {"sha": "b2", "commit": {"message": "feat: newer\n\ndetails"}}
            ]}
            """;

        var list = await Catalog().GetAsync(Running, Ct);

        Assert.Null(list.Problem);
        var release = Assert.Single(list.Releases);
        Assert.Equal("0.9.0", release.Version);
        Assert.Equal("Self-update", release.Notes);
        Assert.Equal(Head, list.Main!.Commit);
        Assert.Equal("feat: wizard", list.Main.Subject);
        Assert.Equal(2, list.MainChangesTotal);
        Assert.Equal(["feat: newer", "fix: older"], list.MainChanges.Select(c => c.Subject));
    }

    [Fact]
    public async Task An_unreachable_github_is_a_problem_not_an_error()
    {
        var list = await Catalog().GetAsync(null, Ct);

        Assert.Empty(list.Releases);
        Assert.Null(list.Main);
        Assert.Contains("HTTP 404", list.Problem);
    }

    [Fact]
    public async Task Answers_are_kept_for_a_while()
    {
        github.Routes["/repos/container-forest/container-forest/releases?per_page=20"] = "[]";
        github.Routes["/repos/container-forest/container-forest/actions/workflows/images.yml/runs?branch=main&event=push&status=success&per_page=1"] =
            """{"workflow_runs": []}""";
        var catalog = Catalog();

        await catalog.GetAsync(null, Ct);
        await catalog.GetAsync(null, Ct);

        Assert.Equal(2, github.Requests);
    }

    private GitHubReleaseCatalog Catalog() =>
        new(github, new SystemUpdateOptions(), TimeProvider.System, NullLogger<GitHubReleaseCatalog>.Instance);

    private sealed class FakeGitHub : HttpMessageHandler
    {
        public Dictionary<string, string> Routes { get; } = [];

        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Assert.Equal("api.github.com", request.RequestUri!.Host);
            return Task.FromResult(Routes.TryGetValue(request.RequestUri.PathAndQuery, out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
