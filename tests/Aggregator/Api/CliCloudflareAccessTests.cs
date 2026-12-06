using System.CommandLine;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ContainerForest.Cli;
using ContainerForest.Cli.Access;
using ContainerForest.Cli.Api;
using ContainerForest.Cli.Commands;
using ContainerForest.Cli.Configuration;
using ContainerForest.Cli.Login;

namespace ContainerForest.Aggregator.Api.Tests;

/// <summary>
/// The CLI behind Cloudflare Access (ADR-0025): a fake Access in front of the aggregator in memory redirects every
/// request without its token to its login page, and passes the rest on with <c>Cf-Access-Jwt-Assertion</c>.
/// </summary>
public sealed class CliCloudflareAccessTests : IDisposable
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
    public async Task Login_behind_access_gets_the_access_token_through_the_browser_then_signs_in()
    {
        await using var app = new AggregatorApp();
        var access = new FakeAccess(app);
        var browser = new Browser(app, access);

        var login = await RunAsync(app, access, browser, interactive: true, "login", "http://localhost");
        var whoami = await RunAsync(app, access, browser, interactive: true, "whoami", "-o", "json");

        Assert.Equal(0, login.ExitCode);
        Assert.Contains("behind Cloudflare Access", login.Error);
        Assert.Contains("Logged in to http://localhost/ as admin", login.Error);
        Assert.Equal(0, whoami.ExitCode);
        Assert.Equal(AggregatorApp.AdminUserName, JsonDocument.Parse(whoami.Output).RootElement.GetProperty("userName").GetString());
        Assert.Equal(1, browser.AccessSignIns);
        Assert.Equal(access.Token, SavedAccessToken());
        // The token travels only sealed: the redirect to 127.0.0.1 never carries it in plain text.
        Assert.DoesNotContain(access.Token, browser.LoopbackUrls.Single(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_expired_access_token_is_renewed_before_the_request()
    {
        await using var app = new AggregatorApp();
        var access = new FakeAccess(app);
        var browser = new Browser(app, access);
        await RunAsync(app, access, browser, interactive: true, "login", "http://localhost");

        access.Token = FakeAccess.Jwt(DateTimeOffset.UtcNow.AddHours(1));
        SaveAccessToken(FakeAccess.Jwt(DateTimeOffset.UtcNow.AddMinutes(-1)));
        var whoami = await RunAsync(app, access, browser, interactive: true, "whoami");

        Assert.Equal(0, whoami.ExitCode);
        Assert.Equal(2, browser.AccessSignIns);
        Assert.Equal(1, access.Challenges); // only the login's first request met the challenge
        Assert.Equal(access.Token, SavedAccessToken());
    }

    [Fact]
    public async Task A_token_access_no_longer_accepts_is_renewed_after_the_challenge_and_the_request_sent_again()
    {
        await using var app = new AggregatorApp();
        var access = new FakeAccess(app);
        var browser = new Browser(app, access);
        await RunAsync(app, access, browser, interactive: true, "login", "http://localhost");

        access.Token = FakeAccess.Jwt(DateTimeOffset.UtcNow.AddHours(2));
        var whoami = await RunAsync(app, access, browser, interactive: true, "whoami");

        Assert.Equal(0, whoami.ExitCode);
        Assert.Equal(2, browser.AccessSignIns);
        Assert.Equal(access.Token, SavedAccessToken());
    }

    [Fact]
    public async Task Without_a_person_at_the_terminal_the_cli_explains_instead_of_opening_a_browser()
    {
        await using var app = new AggregatorApp();
        var access = new FakeAccess(app);
        var browser = new Browser(app, access);

        var login = await RunAsync(app, access, browser, interactive: false, "login", "http://localhost");

        Assert.Equal(ExitCodes.Unauthenticated, login.ExitCode);
        Assert.Contains("is behind Cloudflare Access", login.Error);
        Assert.Contains(CloudflareAccess.ClientIdVariable, login.Error);
        Assert.Equal(0, browser.AccessSignIns);
    }

    [Fact]
    public async Task A_service_token_from_the_environment_gets_through_without_a_browser()
    {
        await using var app = new AggregatorApp();
        var access = new FakeAccess(app);
        var browser = new Browser(app, access);
        var token = await CreateTokenAsync(app);
        var variables = new Dictionary<string, string>
        {
            [CloudflareAccess.ClientIdVariable] = FakeAccess.ServiceClientId,
            [CloudflareAccess.ClientSecretVariable] = FakeAccess.ServiceClientSecret,
        };

        var whoami = await RunAsync(app, access, browser, interactive: false, variables, "--url", "http://localhost", "--token", token, "whoami");

        Assert.Equal(0, whoami.ExitCode);
        Assert.Equal(0, browser.AccessSignIns);
        Assert.Null(SavedAccessToken());
    }

    [Fact]
    public async Task Logout_forgets_the_access_token()
    {
        await using var app = new AggregatorApp();
        var access = new FakeAccess(app);
        var browser = new Browser(app, access);
        await RunAsync(app, access, browser, interactive: true, "login", "http://localhost");

        var logout = await RunAsync(app, access, browser, interactive: true, "logout");

        Assert.Equal(0, logout.ExitCode);
        Assert.Null(SavedAccessToken());
    }

    [Fact]
    public async Task The_handoff_page_without_access_in_front_tells_the_cli_so()
    {
        await using var app = new AggregatorApp();
        var client = app.Server.CreateClient();

        var response = await client.GetAsync($"/api/cli/cloudflare-access?port=4567&state={new string('a', 32)}&key={PublicKey()}", Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"http://127.0.0.1:4567/access?state={new string('a', 32)}&error=not-protected", response.Headers.Location!.OriginalString);
    }

    [Theory]
    [InlineData("port=0&state=aaaaaaaaaaaaaaaaaaaaaaaa&key=K")]
    [InlineData("port=4567&state=short&key=K")]
    [InlineData("port=4567&state=aaaaaaaaaaaaaaaa%2Fevil&key=K")]
    [InlineData("port=4567&state=aaaaaaaaaaaaaaaaaaaaaaaa&key=not-a-key")]
    public async Task The_handoff_page_refuses_requests_that_did_not_come_from_the_cli(string query)
    {
        await using var app = new AggregatorApp();
        var client = app.Server.CreateClient();
        client.DefaultRequestHeaders.Add("Cf-Access-Jwt-Assertion", FakeAccess.Jwt(DateTimeOffset.UtcNow.AddHours(1)));

        var response = await client.GetAsync($"/api/cli/cloudflare-access?{query.Replace("key=K", $"key={PublicKey()}")}", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static string PublicKey()
    {
        using var seal = new AccessTokenSeal();
        return seal.PublicKey;
    }

    private string? SavedAccessToken() =>
        new ConfigStore(configDirectory).Load().CloudflareAccess?.GetValueOrDefault("http://localhost");

    private void SaveAccessToken(string token)
    {
        var store = new ConfigStore(configDirectory);
        var config = store.Load();
        config.CloudflareAccess!["http://localhost"] = token;
        store.Save(config);
    }

    private Task<CliResult> RunAsync(AggregatorApp app, FakeAccess access, Browser browser, bool interactive, params string[] args) =>
        RunAsync(app, access, browser, interactive, new Dictionary<string, string>(), args);

    private async Task<CliResult> RunAsync(
        AggregatorApp app, FakeAccess access, Browser browser, bool interactive, Dictionary<string, string> variables, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var store = new ConfigStore(configDirectory);
        var cloudflare = new CloudflareAccess(
            store,
            name => variables.GetValueOrDefault(name),
            TimeProvider.System,
            interactive ? new BrowserAccessLogin(browser, error, TimeProvider.System) : null);
        var host = new CliHost(
            output,
            error,
            new StringReader(""),
            name => variables.GetValueOrDefault(name),
            store,
            new ForestApiFactory(() => access.CreateHandler(), access: cloudflare),
            browser,
            TimeProvider.System);
        var code = await ForestCli.Build(host).Parse(args).InvokeAsync(new InvocationConfiguration { Output = output, Error = error }, Ct);
        return new CliResult(code, output.ToString(), error.ToString());
    }

    private static async Task<string> CreateTokenAsync(AggregatorApp app)
    {
        var response = await app.CreateClient().PostAsJsonAsync("/api/me/tokens", new { name = "cli", readOnly = false }, Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Created, response);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct)).GetProperty("token").GetString()!;
    }

    private sealed record CliResult(int ExitCode, string Output, string Error);

    /// <summary>Cloudflare Access in front of the aggregator: only its current token or the service token pass.</summary>
    private sealed class FakeAccess(AggregatorApp app)
    {
        public const string ServiceClientId = "client.access";
        public const string ServiceClientSecret = "service-secret";

        public string Token { get; set; } = Jwt(DateTimeOffset.UtcNow.AddHours(24));

        public int Challenges { get; private set; }

        public HttpMessageHandler CreateHandler() => new Gate(this) { InnerHandler = app.Server.CreateHandler() };

        /// <summary>What the browser's request carries after passing Access.</summary>
        public HttpRequestMessage Pass(HttpRequestMessage request)
        {
            request.Headers.Add("Cf-Access-Jwt-Assertion", Token);
            return request;
        }

        public static string Jwt(DateTimeOffset expires)
        {
            static string Part(string json) => Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return $"{Part("""{"alg":"RS256"}""")}.{Part($$"""{"exp":{{expires.ToUnixTimeSeconds()}},"nonce":"{{Guid.NewGuid()}}"}""")}.c2lnbmF0dXJl";
        }

        private sealed class Gate(FakeAccess access) : DelegatingHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var token = request.Headers.TryGetValues("cf-access-token", out var tokens) ? tokens.Single() : null;
                var service = request.Headers.TryGetValues("CF-Access-Client-Id", out var ids) && ids.Single() == ServiceClientId
                    && request.Headers.TryGetValues("CF-Access-Client-Secret", out var secrets) && secrets.Single() == ServiceClientSecret;
                if (token != access.Token && !service)
                {
                    access.Challenges++;
                    var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                    redirect.Headers.Location = new Uri("https://team.cloudflareaccess.com/cdn-cgi/access/login/localhost?kid=1");
                    return Task.FromResult(redirect);
                }

                request.Headers.Remove("cf-access-token");
                request.Headers.Add("Cf-Access-Jwt-Assertion", access.Token);
                return base.SendAsync(request, cancellationToken);
            }
        }
    }

    /// <summary>
    /// The person's browser: passes Access on the handoff page and follows its redirect to the CLI on 127.0.0.1;
    /// approves forest's own login in the panel.
    /// </summary>
    private sealed class Browser(AggregatorApp app, FakeAccess access) : IBrowser
    {
        public int AccessSignIns { get; private set; }

        public List<string> LoopbackUrls { get; } = [];

        public bool TryOpen(Uri page)
        {
            if (page.AbsolutePath == "/api/cli/cloudflare-access")
            {
                AccessSignIns++;
                _ = Task.Run(async () =>
                {
                    var client = app.Server.CreateClient();
                    var response = await client.SendAsync(access.Pass(new HttpRequestMessage(HttpMethod.Get, page.PathAndQuery)));
                    var location = response.Headers.Location!;
                    LoopbackUrls.Add(location.OriginalString);
                    using var loopback = new HttpClient();
                    await loopback.GetAsync(location);
                });
                return true;
            }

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
