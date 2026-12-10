using ContainerForest.Agent.Stacks;
using ContainerForest.Contracts.Agent;

namespace ContainerForest.Agent.Commands;

/// <summary>
/// Hashes the stack's deployed files for the aggregator's drift check (the stack's Compose tab). Reads only; takes no
/// stack lock, so a deployment running at the same time may show a mix of both versions, which the next check corrects.
/// </summary>
public sealed class HashStackFilesHandler(IStackFileStore store, ILogger<HashStackFilesHandler> logger)
    : AgentCommandHandler<HashStackFiles>(logger)
{
    /// <summary>Larger files are not read: the deployment bundle is at most a few MB in total anyway.</summary>
    public const long MaxFileBytes = 8 * 1024 * 1024;

    protected override async Task<CommandResult> ExecuteAsync(
        HashStackFiles command, ICommandProgress progress, CancellationToken cancellationToken)
    {
        var stackName = StackName.Validate(command.StackName);
        var files = await store.HashAsync(stackName, MaxFileBytes, cancellationToken);
        var result = new StackFileHashes { Deployed = files is not null };
        foreach (var file in files ?? [])
        {
            result.Files.Add(new StackFileHash
            {
                Path = file.Path,
                BlobSha = file.BlobSha ?? "",
                State = file.State switch
                {
                    HashedFileState.Present => StackFileState.Present,
                    HashedFileState.Missing => StackFileState.Missing,
                    HashedFileState.NotAFile => StackFileState.NotAFile,
                    _ => StackFileState.TooLarge,
                },
            });
        }

        return new CommandResult { StackFileHashes = result };
    }
}
