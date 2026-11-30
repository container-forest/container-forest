using System.CommandLine;
using ContainerForest.Cli.Api;
using ContainerForest.Cli.Configuration;
using ContainerForest.Cli.Output;

namespace ContainerForest.Cli.Commands;

/// <summary>A node of the command tree: a command that does something, or a group of them (Composite).</summary>
internal interface ICliNode
{
    Command Build(CliHost host);
}

/// <summary>A command that only groups others, e.g. <c>forest stack</c>.</summary>
internal sealed class CommandGroup(string name, string description, params ICliNode[] children) : ICliNode
{
    /// <summary>An old name kept for compatibility: left out of --help.</summary>
    public bool Hidden { get; init; }

    /// <summary>What the group does on its own, e.g. <c>forest secrets access</c> lists; a command without arguments.</summary>
    public ForestCommand? Default { get; init; }

    public Command Build(CliHost host)
    {
        var command = new Command(name, description) { Hidden = Hidden };
        foreach (var child in children)
        {
            command.Add(child.Build(host));
        }

        if (Default is { } own)
        {
            command.SetAction((parseResult, cancellationToken) => host.RunAsync(own, parseResult, cancellationToken));
        }

        return command;
    }
}

/// <summary>
/// A command that does something (Template Method). The host resolves credentials and reports failures;
/// a subclass declares its arguments in <see cref="Configure"/> and does its work in <see cref="ExecuteAsync"/>.
/// </summary>
internal abstract class ForestCommand(string name, string description) : ICliNode
{
    public string Name { get; } = name;

    /// <summary>False for commands that work without a server or token: login, contexts.</summary>
    public virtual bool NeedsConnection => true;

    /// <summary>
    /// For a command that works without a server but does more with one (<see cref="NeedsConnection"/> false): the
    /// credentials are resolved when there are any, and <see cref="CommandContext.HasConnection"/> says so.
    /// </summary>
    public virtual bool UsesConnectionIfSignedIn => false;

    /// <summary>
    /// An old command line kept as a hidden alias (ADR-0021 point 8): the old and the new command, e.g.
    /// ("forest secrets add", "forest secrets protect"). It runs as the new one after a note on standard error.
    /// </summary>
    public (string Old, string New)? Renamed { get; init; }

    public Command Build(CliHost host)
    {
        var command = new Command(Name, description) { Hidden = Renamed is not null };
        Configure(command);
        command.SetAction((parseResult, cancellationToken) => host.RunAsync(this, parseResult, cancellationToken));
        return command;
    }

    internal Task<int> InvokeAsync(CommandContext context)
    {
        if (Renamed is var (old, renamed))
        {
            context.Output.Note($"'{old}' is now '{renamed}'; the old name goes away in a later release.");
        }

        return ExecuteAsync(context);
    }

    /// <summary>Adds the command's own arguments and options.</summary>
    protected virtual void Configure(Command command)
    {
    }

    protected abstract Task<int> ExecuteAsync(CommandContext context);
}

/// <summary>Everything a running command may use.</summary>
internal sealed class CommandContext(
    CliHost host,
    ParseResult parseResult,
    CliOutput output,
    Connection? connection,
    ForestApi? api,
    CancellationToken cancellationToken)
{
    public CliHost Host { get; } = host;

    public ParseResult ParseResult { get; } = parseResult;

    public CliOutput Output { get; } = output;

    public CancellationToken CancellationToken { get; } = cancellationToken;

    /// <summary>Whether there is a server and token: always with <see cref="ForestCommand.NeedsConnection"/>.</summary>
    public bool HasConnection => connection is not null;

    /// <summary>The server and token; only for commands with <see cref="ForestCommand.NeedsConnection"/>.</summary>
    public Connection Connection => connection ?? throw new InvalidOperationException("This command runs without a connection.");

    public ForestApi Api => api ?? throw new InvalidOperationException("This command runs without a connection.");

    public T Value<T>(Argument<T> argument) => ParseResult.GetValue(argument)!;

    public T? Value<T>(Option<T> option) => ParseResult.GetValue(option);
}
