using System.Net;
using ContainerForest.Agent.Configuration;
using ContainerForest.Agent.Connection;

namespace ContainerForest.Agent.Tests.Connection;

public class AgentChannelFactoryTests
{
    [Fact]
    public void Without_a_proxy_the_system_proxy_applies()
    {
        using var handler = AgentChannelFactory.CreateHandler(new ConnectionOptions());

        Assert.True(handler.UseProxy);
        Assert.Null(handler.Proxy);
    }

    [Fact]
    public void Proxy_credentials_come_from_the_user_info_and_stay_out_of_the_address()
    {
        var proxy = new Uri("http://forest%2Dagent:p%40ss:w0rd@proxy.example.com:3128");

        using var handler = AgentChannelFactory.CreateHandler(new ConnectionOptions { Proxy = proxy });

        var webProxy = Assert.IsType<WebProxy>(handler.Proxy);
        Assert.Equal(new Uri("http://proxy.example.com:3128/"), webProxy.Address);
        var credentials = webProxy.Credentials!.GetCredential(webProxy.Address!, "Basic")!;
        Assert.Equal("forest-agent", credentials.UserName);
        Assert.Equal("p@ss:w0rd", credentials.Password);
    }

    [Fact]
    public void Proxy_without_user_info_has_no_credentials()
    {
        var webProxy = AgentChannelFactory.CreateProxy(new Uri("socks5://127.0.0.1:1080"));

        Assert.Equal(new Uri("socks5://127.0.0.1:1080/"), webProxy.Address);
        Assert.Null(webProxy.Credentials);
    }

    [Fact]
    public void Description_hides_the_credentials()
    {
        Assert.Equal(
            "https://proxy.example.com:443",
            AgentChannelFactory.Describe(new Uri("https://user:secret@proxy.example.com")));
    }
}
