using ContainerForest.Agent.Configuration;

namespace ContainerForest.Agent.Tests.Configuration;

public class ConnectionOptionsTests
{
    private static readonly Uri Https = new("https://forest.example.com");
    private static readonly Uri H2c = new("http://localhost:5081");

    [Theory]
    [InlineData(0, true)]
    [InlineData(10, true)]
    [InlineData(20, true)]
    [InlineData(9, false)]
    [InlineData(-1, false)]
    public void Session_lifetime_is_off_or_at_least_ten_seconds(int seconds, bool valid)
    {
        var options = new ConnectionOptions { SessionLifetime = TimeSpan.FromSeconds(seconds) };

        Assert.Equal(valid, options.IsValid(Https));
        Assert.Equal(seconds > 0, options.QuickConnections);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(8192, true)]
    [InlineData(12000, true)]
    [InlineData(8191, false)]
    [InlineData(-1, false)]
    public void Session_bytes_are_off_or_at_least_8_KiB_and_make_connections_quick(int bytes, bool valid)
    {
        var options = new ConnectionOptions { SessionBytes = bytes };

        Assert.Equal(valid, options.IsValid(Https));
        Assert.Equal(bytes > 0, options.CappedConnections);
        Assert.Equal(bytes > 0, options.QuickConnections);
    }

    [Theory]
    [InlineData("http://proxy.example.com:3128", true)]
    [InlineData("http://proxy.example.com", true)]
    [InlineData("https://user:p%40ss@proxy.example.com:443", true)]
    [InlineData("socks5://127.0.0.1:1080", true)]
    [InlineData("socks4a://proxy.example.com:1080", true)]
    [InlineData("socks5://127.0.0.1", false)]
    [InlineData("ftp://proxy.example.com:21", false)]
    [InlineData("http://proxy.example.com:3128/path", false)]
    [InlineData("http://proxy.example.com:3128/?q=1", false)]
    [InlineData("/relative", false)]
    public void Proxy_needs_a_known_scheme_a_host_and_a_port(string proxy, bool valid)
    {
        var options = new ConnectionOptions { Proxy = new Uri(proxy, UriKind.RelativeOrAbsolute) };

        Assert.Equal(valid, options.IsValid(Https));
    }

    [Theory]
    [InlineData("http://proxy.example.com:3128", false)]
    [InlineData("https://proxy.example.com:443", false)]
    [InlineData("socks5://127.0.0.1:1080", true)]
    public void Cleartext_grpc_goes_only_through_socks(string proxy, bool valid)
    {
        var options = new ConnectionOptions { Proxy = new Uri(proxy) };

        Assert.Equal(valid, options.IsValid(H2c));
    }

    [Fact]
    public void Agent_options_check_the_connection()
    {
        var options = new AgentOptions
        {
            ControllerUrl = Https,
            Connection = new ConnectionOptions { SessionLifetime = TimeSpan.FromSeconds(5) },
        };

        Assert.False(options.IsValid());
        options.Connection.SessionLifetime = TimeSpan.FromSeconds(20);
        Assert.True(options.IsValid());
    }
}
