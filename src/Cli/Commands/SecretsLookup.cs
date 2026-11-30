using System.Text.RegularExpressions;
using ContainerForest.Cli.Api.Generated.Models;
using ContainerForest.Cli.Secrets;

namespace ContainerForest.Cli.Commands;

/// <summary>
/// The age keys of the environments and stacks you can see: who each recipient belongs to, and each owner's newest key
/// (the one new files are encrypted for). A stack's own key (ADR-0012) is owned by "environment/stack".
/// </summary>
internal sealed class AggregatorKeys
{
    private readonly Dictionary<string, string> ownerByRecipient = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> newestByOwner = new(StringComparer.Ordinal);

    private AggregatorKeys()
    {
    }

    /// <summary>Recipient → "prod" or "prod/web".</summary>
    public IReadOnlyDictionary<string, string> OwnerByRecipient => ownerByRecipient;

    /// <summary>"prod" or "prod/web" → its newest key.</summary>
    public IReadOnlyDictionary<string, string> NewestByOwner => newestByOwner;

    /// <summary>The environments you can see, with their stacks and keys.</summary>
    public IReadOnlyList<(EnvironmentResponse Environment, IReadOnlyList<StackResponse> Stacks, IReadOnlyList<AgeKeyResponse> Keys)> Environments { get; private set; } = [];

    public static async Task<AggregatorKeys> LoadAsync(CommandContext context)
    {
        var keys = new AggregatorKeys();
        var environments = new List<(EnvironmentResponse, IReadOnlyList<StackResponse>, IReadOnlyList<AgeKeyResponse>)>();
        foreach (var environment in await context.Api.ListEnvironmentsAsync(context.CancellationToken))
        {
            var ageKeys = await context.Api.ListAgeKeysAsync(environment.Id!.Value, context.CancellationToken);
            var stacks = await context.Api.ListStacksAsync(environment.Id!.Value, context.CancellationToken);
            var stackNames = stacks.ToDictionary(s => s.Id!.Value, s => s.Name!);

            // The aggregator lists the newest key first (SecretsInitCommand.RecipientAsync relies on it too).
            foreach (var key in ageKeys)
            {
                var owner = key.StackId is { } stackId
                    ? $"{environment.Name}/{stackNames.GetValueOrDefault(stackId, stackId.ToString())}"
                    : environment.Name!;
                keys.ownerByRecipient[key.Recipient!] = owner;
                keys.newestByOwner.TryAdd(owner, key.Recipient!);
            }

            environments.Add((environment, stacks, ageKeys));
        }

        keys.Environments = environments;
        return keys;
    }

    /// <summary>The owners of the recipients, by name, in order; recipients that are no key you can see are left out.</summary>
    public IReadOnlyList<string> Owners(IEnumerable<string> recipients) =>
        recipients.Where(ownerByRecipient.ContainsKey).Select(r => ownerByRecipient[r]).Distinct().Order(StringComparer.Ordinal).ToList();

    /// <summary>How many of the recipients are no key you can see: recovery or personal keys.</summary>
    public int OtherCount(IEnumerable<string> recipients) => recipients.Distinct().Count(r => !ownerByRecipient.ContainsKey(r));

    /// <summary>
    /// The stacks that deploy from this clone's repository (ADR-0021 point 2), by directory: a stack's directory is
    /// that of its compose file, and its key is the stack's own newest one, else its environment's.
    /// </summary>
    public IReadOnlyList<StackDirectory> StackDirectories(GitWorkTree tree, Action<string> note)
    {
        var remotes = tree.RemoteUrls().Select(RepositoryUrls.Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = new List<(string Directory, string Owner, string Recipient)>();
        foreach (var (environment, stacks, ageKeys) in Environments)
        {
            foreach (var stack in stacks.Where(s => s.RepositoryUrl is { } url && remotes.Contains(RepositoryUrls.Normalize(url))))
            {
                var own = ageKeys.FirstOrDefault(k => k.StackId == stack.Id);
                var shared = ageKeys.FirstOrDefault(k => k.StackId is null);
                if ((own ?? shared) is not { } key)
                {
                    note($"Stack {environment.Name}/{stack.Name} deploys from here, but environment '{environment.Name}' has no age key: " +
                         $"an administrator creates one with 'forest env key create -e {environment.Name}'.");
                    continue;
                }

                var composePath = stack.ComposePath!.TrimStart('/');
                var directory = composePath.Contains('/', StringComparison.Ordinal) ? composePath[..(composePath.LastIndexOf('/') + 1)] : "";
                found.Add((directory, own is null ? environment.Name! : $"{environment.Name}/{stack.Name}", key.Recipient!));
            }
        }

        return found
            .GroupBy(f => f.Directory, StringComparer.Ordinal)
            .Select(g => new StackDirectory(
                g.Key,
                g.Select(f => f.Owner).Distinct().Order(StringComparer.Ordinal).ToList(),
                g.Select(f => f.Recipient).Distinct().ToList()))
            .OrderByDescending(d => d.Directory.Length)
            .ThenBy(d => d.Directory, StringComparer.Ordinal)
            .ToList();
    }
}

/// <summary>A directory stacks deploy from, and whose keys its secrets are for.</summary>
/// <param name="Directory">"r2/" or "" for the repository root.</param>
/// <param name="Owners">"R2/app" for a stack with its own key, "R2" otherwise.</param>
internal sealed record StackDirectory(string Directory, IReadOnlyList<string> Owners, IReadOnlyList<string> Recipients)
{
    public string Label => Directory.Length == 0 ? "(every other file)" : Directory;

    /// <summary>The innermost of the directories that contains the path, if any.</summary>
    public static StackDirectory? Containing(IReadOnlyList<StackDirectory> directories, string path) =>
        directories.Where(d => path.StartsWith(d.Directory, StringComparison.Ordinal)).MaxBy(d => d.Directory.Length);
}

/// <summary>Compares the URLs of one repository written differently (ADR-0021 point 2).</summary>
internal static partial class RepositoryUrls
{
    /// <summary>
    /// Host and path, without the scheme, the user, the port and a trailing ".git": git@host:org/app.git,
    /// ssh://git@host:2226/org/app and https://host/org/app all become host/org/app. The host is lower-cased.
    /// </summary>
    public static string Normalize(string url)
    {
        url = url.Trim();
        var scheme = Scheme().Match(url);
        string host;
        string path;
        if (scheme.Success)
        {
            var rest = url[scheme.Length..];
            var slash = rest.IndexOf('/', StringComparison.Ordinal);
            host = slash < 0 ? rest : rest[..slash];
            path = slash < 0 ? "" : rest[(slash + 1)..];
            host = host[(host.LastIndexOf('@') + 1)..];
            if (host.LastIndexOf(':') is var colon and >= 0 && !host.EndsWith(']'))
            {
                host = host[..colon];
            }
        }
        else if (url.IndexOf(':', StringComparison.Ordinal) is var colon and > 0 && !url[..colon].Contains('/', StringComparison.Ordinal))
        {
            // scp-like: [user@]host:path
            host = url[..colon];
            host = host[(host.LastIndexOf('@') + 1)..];
            path = url[(colon + 1)..];
        }
        else
        {
            return url.TrimEnd('/');
        }

        path = path.Trim('/');
        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            path = path[..^4];
        }

        return $"{host.ToLowerInvariant()}/{path}";
    }

    [GeneratedRegex(@"^[a-zA-Z][a-zA-Z0-9+.-]*://")]
    private static partial Regex Scheme();
}
