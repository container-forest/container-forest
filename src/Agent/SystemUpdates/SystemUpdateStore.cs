using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ContainerForest.Agent.Configuration;
using ContainerForest.Contracts.Agent;
using Microsoft.Extensions.Options;

namespace ContainerForest.Agent.SystemUpdates;

/// <summary>What the helper of one update does, written by the agent and read by the helper (ADR-0027).</summary>
public sealed record SystemUpdatePlan(string UpdateId, IReadOnlyList<SystemUpdateTarget> Targets, int HealthTimeoutSeconds, DateTimeOffset CreatedAt);

/// <summary>One container to update.</summary>
/// <param name="Component">"aggregator", "web", "agent" or "discord-bot".</param>
/// <param name="Moving">The tag the container's compose file names, e.g. "ghcr.io/container-forest/agent:main".</param>
/// <param name="TargetTag">The immutable tag to put behind it, already pulled.</param>
/// <param name="OldImageId">The image the container ran, kept as <see cref="RollbackTag"/>.</param>
/// <param name="RestoreDirectory">For the aggregator: where its data directory is mounted in the helper; null for others.</param>
public sealed record SystemUpdateTarget(
    string ContainerId,
    string Name,
    string Component,
    string Project,
    string Service,
    string WorkingDirectory,
    IReadOnlyList<string> ConfigFiles,
    IReadOnlyList<string> EnvFiles,
    string Repository,
    string MovingTag,
    string TargetTag,
    string OldImageId,
    string RollbackTag,
    string? RestoreDirectory)
{
    public string Moving => $"{Repository}:{MovingTag}";

    public string Target => $"{Repository}:{TargetTag}";
}

/// <summary>What the helper has done so far, written by the helper and read by <c>GetSystemUpdate</c>.</summary>
public sealed record SystemUpdateProgress(SystemUpdateState State, IReadOnlyList<string> Log, IReadOnlyList<string> UpdatedContainerIds);

/// <summary>
/// The files of updates in the agent's data directory, which the helper mounts at the same path:
/// <c>updates/&lt;id&gt;/plan.json</c> and <c>status.json</c>, and the marker a new agent writes once connected.
/// </summary>
public sealed partial class SystemUpdateStore(string dataDirectory)
{
    /// <summary>Updates whose files are kept; older ones are removed when a new one starts.</summary>
    public const int KeptUpdates = 10;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public SystemUpdateStore(IOptions<AgentOptions> options)
        : this(options.Value.DataDirectory)
    {
    }

    public string DataDirectory { get; } = dataDirectory;

    /// <summary>Touched by the agent a few seconds into every session the aggregator accepted.</summary>
    public string ConnectedMarker => Path.Combine(DataDirectory, "agent-connected");

    public string Root => Path.Combine(DataDirectory, "updates");

    /// <summary>True for an update id the aggregator may send: a UUID in lower case.</summary>
    public static bool IsValidId(string updateId) => IdPattern().IsMatch(updateId);

    public string PlanPath(string updateId) => Path.Combine(Root, updateId, "plan.json");

    public string StatusPath(string updateId) => Path.Combine(Root, updateId, "status.json");

    public void WritePlan(SystemUpdatePlan plan)
    {
        Directory.CreateDirectory(Path.Combine(Root, plan.UpdateId));
        WriteAtomically(PlanPath(plan.UpdateId), JsonSerializer.Serialize(plan, Json));
    }

    public SystemUpdatePlan? ReadPlan(string updateId) => Read<SystemUpdatePlan>(PlanPath(updateId));

    public void WriteProgress(string updateId, SystemUpdateProgress progress) =>
        WriteAtomically(StatusPath(updateId), JsonSerializer.Serialize(progress, Json));

    public SystemUpdateProgress? ReadProgress(string updateId) => Read<SystemUpdateProgress>(StatusPath(updateId));

    public bool Exists(string updateId) => Directory.Exists(Path.Combine(Root, updateId));

    /// <summary>When the agent last connected; null when it never wrote the marker.</summary>
    public DateTimeOffset? LastConnectedAt()
    {
        var info = new FileInfo(ConnectedMarker);
        return info.Exists ? new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero) : null;
    }

    /// <summary>Does nothing when the data directory does not exist (yet): there is no helper to read the marker then.</summary>
    public void MarkConnected(DateTimeOffset now)
    {
        if (!Directory.Exists(DataDirectory))
        {
            return;
        }

        File.WriteAllText(ConnectedMarker, now.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        File.SetLastWriteTimeUtc(ConnectedMarker, now.UtcDateTime);
    }

    /// <summary>Removes the files of all but the newest <see cref="KeptUpdates"/> updates.</summary>
    public void Prune()
    {
        if (!Directory.Exists(Root))
        {
            return;
        }

        foreach (var old in new DirectoryInfo(Root).EnumerateDirectories()
            .Where(d => d.LinkTarget is null && IsValidId(d.Name))
            .OrderByDescending(d => d.CreationTimeUtc)
            .Skip(KeptUpdates))
        {
            old.Delete(recursive: true);
        }
    }

    private static T? Read<T>(string path)
        where T : class
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void WriteAtomically(string path, string content)
    {
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, content);
        File.Move(temporary, path, overwrite: true);
    }

    [GeneratedRegex(@"^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\z", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();
}
