using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Serialization;
using ContainerForest.Cli.Updates;

namespace ContainerForest.Cli.Commands;

/// <summary>
/// <c>forest cli update</c>: replaces this binary with a release's from GitHub (ADR-0029). The latest release by default,
/// a given one with <c>--to</c>, the signed-in server's with <c>--match-server</c>; <c>--rollback</c> puts the
/// previous binary back.
/// </summary>
internal sealed class CliUpdateCommand() : ForestCommand("update", "Update this forest binary from the project's GitHub releases.")
{
    private readonly Option<bool> check = new("--check") { Description = "Only say whether there is a newer release." };

    private readonly Option<string?> to = new("--to")
    {
        Description = "Install this release instead of the latest, e.g. 0.24.0; older ones too.",
        HelpName = "version",
    };

    private readonly Option<bool> matchServer = new("--match-server")
    {
        Description = "Install the release of the aggregator you're signed in to.",
    };

    private readonly Option<bool> rollback = new("--rollback") { Description = "Put back the forest the last update replaced." };

    private readonly Option<bool> force = new("--force") { Description = "Install even if this version is already installed." };

    public override bool NeedsConnection => false;

    public override bool UsesConnectionIfSignedIn => true;

    protected override void Configure(Command command)
    {
        command.Add(check);
        command.Add(to);
        command.Add(matchServer);
        command.Add(rollback);
        command.Add(force);
        command.Validators.Add(result =>
        {
            var chosen = new[] { result.GetValue(to) is not null, result.GetValue(matchServer), result.GetValue(rollback) }.Count(c => c);
            if (chosen > 1)
            {
                result.AddError("--to, --match-server and --rollback exclude each other.");
            }

            if (result.GetValue(rollback) && result.GetValue(check))
            {
                result.AddError("--rollback can't be combined with --check.");
            }
        });
    }

    protected override async Task<int> ExecuteAsync(CommandContext context)
    {
        var updater = context.Host.Updater;
        var current = CliVersion.Parse(CliVersion.Current) ?? new Version(0, 0, 0);
        var output = context.Output;
        var cancellationToken = context.CancellationToken;

        if (context.Value(rollback))
        {
            var installation = updater.Installation;
            if (installation.Refusal() is { } refusal)
            {
                throw new CliException($"Can't roll back: {refusal}");
            }

            var previous = File.Exists(installation.PreviousPath)
                ? await updater.ReportedVersionAsync(installation.PreviousPath, cancellationToken)
                : null;
            installation.RollBack();
            output.Done($"forest {current.ToString(3)} → {previous?.ToString(3) ?? "the previous binary"} ({installation.ExecutablePath}).");
            return ExitCodes.Ok;
        }

        var server = context.HasConnection || context.Value(matchServer) ? await ServerVersionAsync(context) : null;
        CliRelease release;
        if (context.Value(to) is { } wanted)
        {
            var version = CliVersion.Parse(wanted)
                ?? throw new CliException($"'{wanted}' isn't a release version like 0.24.0.", ExitCodes.Usage);
            release = await updater.GetReleaseAsync(version, cancellationToken);
        }
        else if (context.Value(matchServer))
        {
            release = await updater.GetReleaseAsync(
                server ?? throw new CliException("Can't tell the aggregator's version; are you signed in? See 'forest whoami'."),
                cancellationToken);
        }
        else
        {
            release = await updater.GetLatestAsync(cancellationToken);
        }

        var explicitTarget = context.Value(to) is not null || context.Value(matchServer);
        var available = explicitTarget ? release.Version != current : release.Version > current;
        if (context.Value(check))
        {
            await ReportCheckAsync(output, current, release, server, available, explicitTarget);
            return ExitCodes.Ok;
        }

        if (!available && !context.Value(force))
        {
            output.Done(release.Version == current
                ? $"forest {current.ToString(3)} is up to date."
                : $"forest {current.ToString(3)} is newer than the latest release {release.Version.ToString(3)}; nothing to do.");
            return ExitCodes.Ok;
        }

        if (server is not null && release.Version > server && !context.Value(matchServer))
        {
            output.Note(
                $"The aggregator runs {server.ToString(3)}: commands newer than it may not work there. 'forest cli update --match-server' installs its version.");
        }

        output.Note($"Downloading forest {release.Tag} from github.com/{updater.Repository}…");
        await updater.InstallAsync(release, cancellationToken);
        output.Done(
            $"forest {current.ToString(3)} → {release.Version.ToString(3)} ({updater.Installation.ExecutablePath}). 'forest cli update --rollback' goes back.");
        return ExitCodes.Ok;
    }

    private static async Task ReportCheckAsync(
        Output.CliOutput output, Version current, CliRelease release, Version? server, bool available, bool explicitTarget)
    {
        if (output.IsJson)
        {
            var result = new CliUpdateCheck(current.ToString(3), release.Version.ToString(3), available, server?.ToString(3));
            await output.Out.WriteLineAsync(JsonSerializer.Serialize(result, CliCommandsJsonContext.Default.CliUpdateCheck));
            return;
        }

        var target = explicitTarget ? $"Release {release.Version.ToString(3)}" : $"The latest release is {release.Version.ToString(3)}";
        output.Done(available
            ? $"{target}; this forest is {current.ToString(3)}. Run 'forest cli update{(explicitTarget ? " --to " + release.Version.ToString(3) : "")}'."
            : $"forest {current.ToString(3)} is up to date.");
        if (server is not null && server != release.Version)
        {
            output.Note($"The aggregator runs {server.ToString(3)}.");
        }
    }

    /// <summary>The signed-in aggregator's version; null when it can't be read, which only costs the warning.</summary>
    internal static async Task<Version?> ServerVersionAsync(CommandContext context)
    {
        if (!context.HasConnection)
        {
            return null;
        }

        try
        {
            return CliVersion.Parse((await context.Api.GetInfoAsync(context.CancellationToken)).Version);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }
}

/// <summary><c>forest cli version</c>: this CLI's version and, when signed in, the aggregator's.</summary>
internal sealed class CliVersionCommand() : ForestCommand("version", "Show this forest's version, and the aggregator's when you're signed in.")
{
    public override bool NeedsConnection => false;

    public override bool UsesConnectionIfSignedIn => true;

    protected override async Task<int> ExecuteAsync(CommandContext context)
    {
        var server = await CliUpdateCommand.ServerVersionAsync(context);
        var serverUrl = context.HasConnection ? context.Connection.Url.ToString() : null;
        if (context.Output.IsJson)
        {
            var result = new CliVersionInfo(CliVersion.Current, Environment.ProcessPath, server?.ToString(3), serverUrl);
            await context.Output.Out.WriteLineAsync(JsonSerializer.Serialize(result, CliCommandsJsonContext.Default.CliVersionInfo));
            return ExitCodes.Ok;
        }

        await context.Output.Out.WriteLineAsync($"CLI:    {CliVersion.Current} ({Environment.ProcessPath ?? "-"})");
        if (serverUrl is not null)
        {
            await context.Output.Out.WriteLineAsync($"Server: {server?.ToString(3) ?? "unknown"} ({serverUrl})");
        }

        return ExitCodes.Ok;
    }
}

internal sealed record CliUpdateCheck(string Current, string Target, bool UpdateAvailable, string? Server);

internal sealed record CliVersionInfo(string Version, string? Path, string? ServerVersion, string? Server);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(CliUpdateCheck))]
[JsonSerializable(typeof(CliVersionInfo))]
internal sealed partial class CliCommandsJsonContext : JsonSerializerContext;
