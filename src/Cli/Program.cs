using ContainerForest.Cli.Commands;
using ContainerForest.Cli.Updates;

namespace ContainerForest.Cli;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        // A rollback on Windows had to leave the replaced binary behind while it ran (ADR-0029).
        if (Environment.ProcessPath is { } path)
        {
            new CliInstallation(path).CleanUp();
        }

        var parseResult = ForestCli.Build(CliHost.FromProcess()).Parse(args);
        var exitCode = await parseResult.InvokeAsync();

        // System.CommandLine reports a wrong command line with 1, which forest keeps for failed operations.
        return parseResult.Errors.Count > 0 ? ExitCodes.Usage : exitCode;
    }
}
