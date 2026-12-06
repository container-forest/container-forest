using System.CommandLine;
using ContainerForest.Cli.Api.Generated.Models;
using ContainerForest.Cli.Output;

namespace ContainerForest.Cli.Commands;

/// <summary>
/// <c>forest recovery-key list</c> (ADR-0024): the age keys registered on the aggregator that may read secrets besides
/// its own keys, removed ones included.
/// </summary>
internal sealed class RecoveryKeyListCommand() : ForestCommand("list", "List the registered recovery keys, removed ones included.")
{
    protected override async Task<int> ExecuteAsync(CommandContext context)
    {
        var keys = await context.Api.ListRecoveryKeysAsync(context.CancellationToken);
        await context.Output.ListAsync(
            keys,
            items =>
            {
                var table = new Table("NAME", "RECIPIENT", "ENVIRONMENT", "DESCRIPTION", "REGISTERED", "REMOVED");
                foreach (var key in items)
                {
                    table.AddRow(
                        key.Name,
                        key.Recipient,
                        key.EnvironmentName ?? "(every)",
                        key.Description,
                        $"{CliOutput.Time(key.CreatedAt)} by {key.CreatedBy}",
                        key.RemovedAt is { } removed ? $"{CliOutput.Time(removed)} by {key.RemovedBy}" : null);
                }

                return table;
            },
            "No recovery key is registered: only the aggregator can decrypt the secrets.");
        return ExitCodes.Ok;
    }
}

/// <summary>
/// <c>forest recovery-key add &lt;name&gt; &lt;age1…&gt; [--env E]</c>: registers a public key; administrators, or an
/// environment's administrators for a key of that environment. The private part never goes to the aggregator.
/// </summary>
internal sealed class RecoveryKeyAddCommand() : ForestCommand("add", "Register an age public key that may read secrets besides the aggregator (administrators).")
{
    private readonly Argument<string> name = new("name") { Description = "A name: lowercase letters, digits, '.', '_' and '-', e.g. offline-backup." };

    private readonly Argument<string> recipient = new("recipient") { Description = "The age public key (age1…); never the secret key." };

    private readonly Option<string?> environment = new("--env", "-e")
    {
        Description = "The one environment it may read (its administrators may register it); every environment without it.",
    };

    private readonly Option<string?> description = new("--description") { Description = "Where it is kept, who holds it." };

    protected override void Configure(Command command)
    {
        command.Add(name);
        command.Add(recipient);
        command.Add(environment);
        command.Add(description);
    }

    protected override async Task<int> ExecuteAsync(CommandContext context)
    {
        var key = context.Value(recipient).Trim();
        if (key.StartsWith("AGE-SECRET-KEY-", StringComparison.OrdinalIgnoreCase))
        {
            throw new CliException(
                "That is a secret key: register only its public part ('age-keygen -y <file>'), and keep the secret one offline.", ExitCodes.Usage);
        }

        var environmentId = context.Value(environment) is { } named
            ? (await context.Api.ResolveEnvironmentAsync(named, null, context.CancellationToken)).Id
            : null;
        var registered = await context.Api.RegisterRecoveryKeyAsync(
            new RegisterRecoveryKeyRequest
            {
                Name = context.Value(name),
                Recipient = key,
                EnvironmentId = environmentId,
                Description = context.Value(description),
            },
            context.CancellationToken);
        if (context.Output.IsJson)
        {
            await context.Output.ItemAsync(registered, _ => []);
            return ExitCodes.Ok;
        }

        context.Output.Done(
            $"Recovery key {registered.Name} is registered for {registered.EnvironmentName ?? "every environment"}. " +
            "Add it to the repositories: 'forest repo reencrypt --dry-run', then without --dry-run (or 'forest secrets sync' in a clone).");
        return ExitCodes.Ok;
    }
}

/// <summary><c>forest recovery-key remove &lt;name&gt;</c>: takes a key out of the register; it is not revoked (ADR-0024 point 6).</summary>
internal sealed class RecoveryKeyRemoveCommand() : ForestCommand("remove", "Remove a recovery key from the register; what git holds stays readable with it.")
{
    private readonly Argument<string> name = new("name") { Description = "The key's name, see 'forest recovery-key list'." };

    private readonly Option<bool> yes = Confirmation.Option();

    protected override void Configure(Command command)
    {
        command.Add(name);
        command.Add(yes);
    }

    protected override async Task<int> ExecuteAsync(CommandContext context)
    {
        var keys = await context.Api.ListRecoveryKeysAsync(context.CancellationToken);
        var key = keys.FirstOrDefault(k => k.Name == context.Value(name) && k.RemovedAt is null)
            ?? throw new CliException($"No recovery key in use is named '{context.Value(name)}'; see 'forest recovery-key list'.", ExitCodes.Usage);
        Confirmation.Require(context, yes, $"remove recovery key {key.Name}; it still reads every file in git it was a recipient of");
        await context.Api.RemoveRecoveryKeyAsync(key.Id!.Value, context.CancellationToken);
        context.Output.Done($"Recovery key {key.Name} is removed from the register.");
        context.Output.Note(
            "Re-encrypt the repositories so new versions of the files are closed to it ('forest repo reencrypt'), and change the secret " +
            "values it could read: removing a key does not revoke it.");
        return ExitCodes.Ok;
    }
}

/// <summary>
/// <c>forest repo reencrypt [&lt;repository&gt;] [--env E] [--drop-unregistered] [--dry-run]</c> (ADR-0024 point 5): the
/// aggregator brings the repositories stacks deploy from in line with the registered keys, one commit per branch.
/// Always shows the dry run first; the run takes its heads, so a branch that moved in between is marked.
/// </summary>
internal sealed class RepoReencryptCommand() : ForestCommand("reencrypt", "Re-encrypt repositories' secrets for the registered keys, through the aggregator.")
{
    private readonly Argument<string?> repository = new("repository") { Description = "Repository name, address or id; all by default.", Arity = ArgumentArity.ZeroOrOne };

    private readonly Option<string?> environment = new("--env", "-e") { Description = "Only repositories stacks of this environment deploy from." };

    private readonly Option<bool> dropUnregistered = new("--drop-unregistered") { Description = "Also remove keys nobody registered from the rules." };

    private readonly Option<bool> dryRun = new("--dry-run") { Description = "Only show what would change." };

    private readonly Option<bool> yes = Confirmation.Option();

    protected override void Configure(Command command)
    {
        command.Add(repository);
        command.Add(environment);
        command.Add(dropUnregistered);
        command.Add(dryRun);
        command.Add(yes);
    }

    protected override async Task<int> ExecuteAsync(CommandContext context)
    {
        var request = new ReencryptionRequestBody
        {
            RepositoryId = context.Value(repository) is { } named ? (await context.Api.FindRepositoryAsync(named, context.CancellationToken)).Id : null,
            EnvironmentId = context.Value(environment) is { } env ? (await context.Api.ResolveEnvironmentAsync(env, null, context.CancellationToken)).Id : null,
            DropUnregistered = context.Value(dropUnregistered),
            DryRun = true,
        };
        var plan = await context.Api.ReencryptAsync(request, context.CancellationToken);
        var planned = plan.Branches?.Count(b => b.Status == ReencryptionStatus.Planned) ?? 0;
        if (context.Value(dryRun) || planned == 0)
        {
            return await ReportAsync(context, plan);
        }

        await ReportAsync(context, plan);
        Confirmation.Require(context, yes, $"commit re-encrypted secrets to {planned} repository branch(es)");
        request.DryRun = false;
        request.ExpectedHeads = new ReencryptionRequestBody_expectedHeads
        {
            AdditionalData = (plan.Branches ?? []).Where(b => b.Head is not null).ToDictionary(b => b.Key!, b => (object)b.Head!),
        };
        return await ReportAsync(context, await context.Api.ReencryptAsync(request, context.CancellationToken));
    }

    private static async Task<int> ReportAsync(CommandContext context, ReencryptionResponse result)
    {
        if (context.Output.IsJson)
        {
            await context.Output.ItemAsync(result, _ => []);
            return result.Branches?.Any(b => b.Status == ReencryptionStatus.Failed) == true ? ExitCodes.Failed : ExitCodes.Ok;
        }

        var branches = result.Branches ?? [];
        var table = new Table("REPOSITORY", "BRANCH", "STATUS", "FILES", "CHANGES");
        foreach (var branch in branches)
        {
            var changes = (branch.Rules ?? []).SelectMany(r => (r.Added ?? []).Select(a => "+" + a).Concat((r.Removed ?? []).Select(d => "-" + d)))
                .Concat((branch.Files ?? []).SelectMany(f => (f.Added ?? []).Select(a => "+" + a).Concat((f.Removed ?? []).Select(d => "-" + d))))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            table.AddRow(
                branch.Repository,
                branch.Branch,
                (branch.Status?.ToString() ?? "?") + (branch.Commit is { } commit ? $" {commit[..Math.Min(12, commit.Length)]}" : "") + (branch.HeadMoved == true ? " (head moved)" : ""),
                (branch.Files?.Count ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture),
                branch.Reason ?? string.Join(", ", changes));
        }

        table.Render(context.Output.Out);
        foreach (var branch in branches)
        {
            foreach (var file in branch.Files?.Where(f => f.NewDataKey == true) ?? [])
            {
                context.Output.Note($"{branch.Repository}: {file.Path} gets a new data key.");
            }

            foreach (var left in branch.LeftOut ?? [])
            {
                context.Output.Note($"{branch.Repository}: {left.Path} is left as it is: {left.Reason}");
            }

            if (branch.Unregistered is { Count: > 0 } unregistered)
            {
                context.Output.Note($"{branch.Repository}@{branch.Branch}: keys nobody registered: {string.Join(", ", unregistered)} (--drop-unregistered removes them).");
            }
        }

        if (result.RemovedKeys is { Count: > 0 } removed)
        {
            context.Output.Note(
                $"{string.Join(", ", removed)}: still read everything git holds already. Change those secrets: removing a key does not revoke it.");
        }

        if (result.DryRun == true && branches.Any(b => b.Status == ReencryptionStatus.Planned))
        {
            context.Output.Note("A dry run: nothing is committed.");
        }

        return branches.Any(b => b.Status == ReencryptionStatus.Failed) ? ExitCodes.Failed : ExitCodes.Ok;
    }
}
