using System.Net;
using System.Text;
using ContainerForest.Cli.Access;
using ContainerForest.Cli.Login;

namespace ContainerForest.Cli.Tests.Access;

public class CloudflareAccessTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(HttpStatusCode.Found, "https://team.cloudflareaccess.com/cdn-cgi/access/login/forest.example.com?kid=1", true)]
    [InlineData(HttpStatusCode.Redirect, "/cdn-cgi/access/login/forest.example.com", true)]
    [InlineData(HttpStatusCode.Found, "https://forest.example.com/login", false)]
    [InlineData(HttpStatusCode.OK, "https://team.cloudflareaccess.com/", false)]
    public void A_redirect_to_the_access_login_page_is_a_challenge(HttpStatusCode status, string location, bool challenge) =>
        Assert.Equal(challenge, CloudflareAccess.IsChallenge(status, new Uri(location, UriKind.RelativeOrAbsolute), []));

    [Fact]
    public void A_401_is_a_challenge_only_with_access_authenticate()
    {
        Assert.True(CloudflareAccess.IsChallenge(HttpStatusCode.Unauthorized, null, ["Cloudflare-Access resource_metadata=\"https://x/\""]));
        Assert.False(CloudflareAccess.IsChallenge(HttpStatusCode.Unauthorized, null, ["Bearer"]));
    }

    [Fact]
    public void The_expiry_comes_from_the_payload()
    {
        var expires = DateTimeOffset.FromUnixTimeSeconds(1_900_000_000);
        var token = Jwt($$"""{"exp":{{expires.ToUnixTimeSeconds()}}}""");

        Assert.Equal(expires, AccessJwt.ExpiresAt(token));
        Assert.True(AccessJwt.IsFresh(token, expires.AddMinutes(-5)));
        Assert.False(AccessJwt.IsFresh(token, expires.AddSeconds(-10)));
        Assert.Null(AccessJwt.ExpiresAt("not.a-jwt"));
        Assert.False(AccessJwt.IsFresh("opaque", expires.AddDays(-1)));
    }

    [Fact]
    public void A_sealed_token_that_was_tampered_with_does_not_open()
    {
        using var seal = new AccessTokenSeal();

        Assert.Null(seal.Open("AAAA.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", "state"));
        Assert.Null(seal.Open("garbage", "state"));
    }

    [Fact]
    public async Task The_loopback_hands_over_the_query_of_the_access_path()
    {
        using var signal = LoopbackSignal.Start(LoopbackSignal.AccessPath);
        using var browser = new HttpClient();

        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync($"http://127.0.0.1:{signal.Port}/done?result=approved", Ct)).StatusCode);
        var response = await browser.GetAsync($"http://127.0.0.1:{signal.Port}/access?state=abc&token=x.y_-", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var query = await signal.Received.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal("abc", query["state"]);
        Assert.Equal("x.y_-", query["token"]);
    }

    private static string Jwt(string payload)
    {
        static string Part(string json) => Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"{Part("""{"alg":"RS256"}""")}.{Part(payload)}.c2ln";
    }
}
