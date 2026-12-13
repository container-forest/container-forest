using ContainerForest.Agent.Commands;
using ContainerForest.Agent.Stacks;
using ContainerForest.Contracts.Agent;
using Microsoft.Extensions.Logging.Abstractions;

namespace ContainerForest.Agent.Tests.Commands;

/// <summary>Hashing a stack's deployed files for the aggregator's drift check.</summary>
public sealed class HashStackFilesHandlerTests
{
    private readonly FakeStackFileStore store = new();
    private readonly RecordingProgress progress = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Hashes_of_a_deployed_stack_are_returned_by_state()
    {
        store.Hashes["web"] =
        [
            new HashedStackFile("compose.yaml", HashedFileState.Present, "8623eb816ef9f66b499e0ae5eb16f33399807f2c"),
            new HashedStackFile("conf/site.conf", HashedFileState.Missing, null),
            new HashedStackFile("conf", HashedFileState.NotAFile, null),
        ];

        var result = await Handler().HandleAsync(Message("web"), progress, Ct);

        Assert.Null(result.Error);
        Assert.True(result.StackFileHashes.Deployed);
        Assert.Equal(
            [("compose.yaml", StackFileState.Present, "8623eb816ef9f66b499e0ae5eb16f33399807f2c"), ("conf/site.conf", StackFileState.Missing, ""),
             ("conf", StackFileState.NotAFile, "")],
            result.StackFileHashes.Files.Select(f => (f.Path, f.State, f.BlobSha)));
    }

    [Fact]
    public async Task A_stack_never_deployed_here_says_so()
    {
        var result = await Handler().HandleAsync(Message("web"), progress, Ct);

        Assert.Null(result.Error);
        Assert.False(result.StackFileHashes.Deployed);
        Assert.Empty(result.StackFileHashes.Files);
    }

    [Fact]
    public async Task An_invalid_stack_name_is_refused()
    {
        var result = await Handler().HandleAsync(Message("../etc"), progress, Ct);

        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    private HashStackFilesHandler Handler() => new(store, NullLogger<HashStackFilesHandler>.Instance);

    private static ControllerMessage Message(string stack) =>
        new() { RequestId = "r1", HashStackFiles = new HashStackFiles { StackName = stack } };
}
