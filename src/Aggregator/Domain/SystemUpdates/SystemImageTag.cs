using System.Text.RegularExpressions;

namespace ContainerForest.Aggregator.Domain.SystemUpdates;

/// <summary>The parts of container-forest that update themselves (ADR-0027), by the value of their image's component label.</summary>
public enum SystemComponent
{
    Aggregator,
    Web,
    Agent,
    DiscordBot,
}

public static class SystemComponents
{
    /// <summary>The value of the <c>com.container-forest.component</c> label; null for anything else.</summary>
    public static SystemComponent? Parse(string? label) => label switch
    {
        "aggregator" => SystemComponent.Aggregator,
        "web" => SystemComponent.Web,
        "agent" => SystemComponent.Agent,
        "discord-bot" => SystemComponent.DiscordBot,
        _ => null,
    };

    /// <summary>The step of a run that updates the component.</summary>
    public static UpdateStep StepOf(SystemComponent component) => component switch
    {
        SystemComponent.Aggregator or SystemComponent.Web => UpdateStep.Aggregator,
        SystemComponent.Agent => UpdateStep.Agents,
        _ => UpdateStep.DiscordBot,
    };
}

/// <summary>What a run installs: the head of <c>main</c> by its commit, or a release by its version.</summary>
public enum UpdateChannel
{
    Main,
    Release,
}

/// <summary>Which builds a container follows, read from the tag in its compose file; the agent checks the same (ADR-0027).</summary>
public enum ImageTrack
{
    /// <summary>A fixed tag or a digest: only a change of the compose file updates it.</summary>
    Pinned,

    /// <summary><c>:main</c>, moved by every build of main.</summary>
    Main,

    /// <summary><c>:latest</c>, moved by every release.</summary>
    Latest,

    /// <summary><c>:X.Y</c>, moved by the releases of one minor version.</summary>
    Minor,
}

/// <summary>The tag of a container-forest image as its compose file names it.</summary>
public sealed partial record SystemImageTag(ImageTrack Track, string? Tag)
{
    /// <param name="image">The configured reference, e.g. "ghcr.io/container-forest/agent:main".</param>
    public static SystemImageTag Parse(string image)
    {
        if (image.Contains('@', StringComparison.Ordinal))
        {
            return new SystemImageTag(ImageTrack.Pinned, null);
        }

        var slash = image.LastIndexOf('/');
        var colon = image.LastIndexOf(':');
        var tag = colon > slash ? image[(colon + 1)..] : "latest";
        return tag switch
        {
            "main" => new SystemImageTag(ImageTrack.Main, tag),
            "latest" => new SystemImageTag(ImageTrack.Latest, tag),
            _ when MinorTag().IsMatch(tag) => new SystemImageTag(ImageTrack.Minor, tag),
            _ => new SystemImageTag(ImageTrack.Pinned, tag),
        };
    }

    /// <summary>A target tag the aggregator may send: a release version or a full commit hash.</summary>
    public static bool IsTarget(UpdateChannel channel, string tag) => channel switch
    {
        UpdateChannel.Main => CommitTag().IsMatch(tag),
        _ => VersionTag().IsMatch(tag),
    };

    /// <summary>Why this container cannot take the target; null when it can.</summary>
    public string? Refuses(UpdateChannel channel, string target) => (Track, channel) switch
    {
        (ImageTrack.Main, UpdateChannel.Main) or (ImageTrack.Latest, UpdateChannel.Release) => null,
        (ImageTrack.Minor, UpdateChannel.Release) when target.StartsWith(Tag + ".", StringComparison.Ordinal) => null,
        (ImageTrack.Minor, UpdateChannel.Release) => $"its compose file follows {Tag}.x; change the tag there to install {target}",
        (ImageTrack.Pinned, _) => $"its compose file pins {(Tag is null ? "a digest" : ":" + Tag)}; change it to :main, :latest or :X.Y to update it here",
        (_, UpdateChannel.Main) => $"its compose file follows :{Tag}, not :main",
        _ => $"its compose file follows :{Tag}, which releases do not move",
    };

    [GeneratedRegex(@"^\d+\.\d+\z")]
    private static partial Regex MinorTag();

    [GeneratedRegex(@"^\d+\.\d+\.\d+\z")]
    private static partial Regex VersionTag();

    [GeneratedRegex(@"^[0-9a-f]{40}\z")]
    private static partial Regex CommitTag();
}
