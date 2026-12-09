using ContainerForest.Agent.Docker;
using Docker.DotNet.Models;

namespace ContainerForest.Agent.Tests.Docker;

public class ContainerDetailsMapperTests
{
    private static ContainerInspectResponse Inspect() => new()
    {
        ID = "abc123",
        Image = "sha256:feed",
        RestartCount = 2,
        Config = new ContainerConfig
        {
            Image = "redis:7",
            Cmd = ["redis-server", "--appendonly", "yes"],
            Env = ["REDIS_PASSWORD=hunter2", "PATH=/usr/bin", "EMPTY", "A_FIRST=x=y"],
            Labels = new Dictionary<string, string> { ["com.docker.compose.service"] = "redis" },
            ExposedPorts = new Dictionary<string, EmptyStruct> { ["6379/tcp"] = default, ["9121/tcp"] = default },
            Healthcheck = new HealthcheckConfig { Test = ["CMD-SHELL", "redis-cli ping"] },
        },
        HostConfig = new HostConfig { RestartPolicy = new RestartPolicy { Name = RestartPolicyKind.UnlessStopped } },
        State = new State
        {
            StartedAt = "2026-12-08T10:00:00.5Z",
            FinishedAt = "0001-01-01T00:00:00Z",
            Health = new Health
            {
                Status = "healthy",
                Log = [new HealthcheckResult { Start = new DateTime(2026, 12, 8, 11, 0, 0, DateTimeKind.Utc), End = new DateTime(2026, 12, 8, 11, 0, 1, DateTimeKind.Utc), Output = "PONG\n" }],
            },
        },
        Mounts =
        [
            new MountPoint { Type = "volume", Name = "redis-data", Source = "/var/lib/docker/volumes/redis-data/_data", Destination = "/data", RW = true },
            new MountPoint { Type = "bind", Source = "/srv/redis.conf", Destination = "/etc/redis.conf", RW = false },
        ],
        NetworkSettings = new NetworkSettings
        {
            Ports = new Dictionary<string, IList<PortBinding>>
            {
                ["6379/tcp"] = [new PortBinding { HostIP = "127.0.0.1", HostPort = "6379" }],
            },
            Networks = new Dictionary<string, EndpointSettings>
            {
                ["app_default"] = new() { IPAddress = "172.19.0.2", Aliases = ["redis"], DNSNames = ["redis", "abc123"] },
            },
        },
    };

    [Fact]
    public void Environment_values_never_leave_the_agent()
    {
        var details = ContainerDetailsMapper.ToDetails(Inspect());

        Assert.Equal(["A_FIRST", "EMPTY", "PATH", "REDIS_PASSWORD"], details.EnvNames);
        Assert.DoesNotContain("hunter2", details.ToString());
    }

    [Fact]
    public void Maps_ports_mounts_networks_and_health()
    {
        var details = ContainerDetailsMapper.ToDetails(Inspect());

        Assert.Equal("redis:7", details.Image);
        Assert.Equal("sha256:feed", details.ImageId);
        Assert.Equal("unless-stopped", details.RestartPolicy);
        Assert.Equal(2, details.RestartCount);
        Assert.Equal(["redis-server", "--appendonly", "yes"], details.Command);
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 10, 0, 0, 500, TimeSpan.Zero).ToUnixTimeMilliseconds(), details.StartedUnixMs);
        Assert.Equal(0, details.FinishedUnixMs);

        Assert.Collection(
            details.Ports,
            p => Assert.Equal((6379, "tcp", "127.0.0.1", "6379"), (p.ContainerPort, p.Protocol, p.HostIp, p.HostPort)),
            p => Assert.Equal((9121, "tcp", ""), (p.ContainerPort, p.Protocol, p.HostPort)));

        // Ordered by destination; a volume's host path is Docker's, not something the user chose.
        Assert.Collection(
            details.Mounts,
            m => Assert.Equal(("volume", "redis-data", "", "/data", false), (m.Type, m.Name, m.Source, m.Destination, m.ReadOnly)),
            m => Assert.Equal(("bind", "/srv/redis.conf", true), (m.Type, m.Source, m.ReadOnly)));

        var network = Assert.Single(details.Networks);
        Assert.Equal(("app_default", "172.19.0.2"), (network.Name, network.IpAddress));
        Assert.Equal(["redis", "abc123"], network.Aliases);

        Assert.Equal("redis", details.Labels["com.docker.compose.service"]);
        Assert.Equal("healthy", details.Health.Status);
        Assert.Equal(["CMD-SHELL", "redis-cli ping"], details.Health.Test);
        Assert.Equal("PONG", details.Health.LastOutput);
    }

    [Fact]
    public void Long_health_output_is_cut()
    {
        var inspect = Inspect();
        inspect.State!.Health!.Log![0].Output = new string('я', 5000);

        var output = ContainerDetailsMapper.ToDetails(inspect).Health.LastOutput;

        Assert.True(System.Text.Encoding.UTF8.GetByteCount(output) <= ContainerDetailsMapper.MaxHealthOutputBytes);
        Assert.EndsWith("…", output);
    }

    [Fact]
    public void No_health_check_means_no_health()
    {
        var inspect = Inspect();
        inspect.Config!.Healthcheck = new HealthcheckConfig { Test = ["NONE"] };

        Assert.Null(ContainerDetailsMapper.ToDetails(inspect).Health);
    }
}
