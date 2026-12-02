using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Infrastructure.Agents;
using ContainerForest.Contracts.Agent;
using Google.Protobuf;

namespace ContainerForest.Aggregator.Infrastructure.Tests.Agents;

public class TerminalBrokerTests
{
    private readonly TerminalBroker broker = new();
    private readonly EnvironmentId environment = EnvironmentId.New();

    [Fact]
    public void A_session_is_claimed_once_with_its_secret_by_its_environment()
    {
        var pending = broker.Register(environment);

        Assert.Null(broker.Claim(EnvironmentId.New(), Hello(pending)));
        Assert.Null(broker.Claim(environment, Hello(pending, secret: new byte[TerminalBroker.SecretLength])));
        Assert.Same(pending, broker.Claim(environment, Hello(pending)));
        Assert.Null(broker.Claim(environment, Hello(pending)));
    }

    [Fact]
    public void A_forgotten_session_cannot_be_claimed()
    {
        var pending = broker.Register(environment);

        broker.Forget(pending);

        Assert.Null(broker.Claim(environment, Hello(pending)));
        Assert.True(pending.Claimed.Task.IsCanceled);
        Assert.Equal(0, broker.PendingCount);
    }

    [Fact]
    public void Secrets_are_random_and_long()
    {
        var first = broker.Register(environment);
        var second = broker.Register(environment);

        Assert.Equal(TerminalBroker.SecretLength, first.Secret.Length);
        Assert.NotEqual(first.Secret, second.Secret);
    }

    private static TerminalHello Hello(PendingTerminal pending, byte[]? secret = null) =>
        new() { SessionId = pending.Id, SessionSecret = ByteString.CopyFrom(secret ?? pending.Secret) };
}
