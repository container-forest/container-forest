using System.Text.RegularExpressions;

namespace ContainerForest.Agent.SystemUpdates;

/// <summary>Which builds a moving tag follows (ADR-0027).</summary>
public enum UpdateChannel
{
    /// <summary>A tag the self-update does not move: X.Y.Z, a commit SHA, a digest, anything else.</summary>
    Pinned,

    /// <summary>"main": the head of the main branch; targets are commit SHAs.</summary>
    Main,

    /// <summary>"latest" (or no tag): the last release; targets are versions.</summary>
    Latest,

    /// <summary>"X.Y": the last patch release of a minor version; targets are versions X.Y.*.</summary>
    Minor,
}

/// <summary>
/// An image reference as a container is configured with it, e.g. "ghcr.io/container-forest/agent:main", split into
/// the repository and the tag the self-update keeps and moves.
/// </summary>
/// <param name="Repository">Everything before the tag, e.g. "ghcr.io/container-forest/agent".</param>
/// <param name="Tag">The tag; "latest" when the reference has none.</param>
public sealed partial record SystemImageReference(string Repository, string Tag, bool HasDigest)
{
    public const int MaxLength = 512;

    /// <summary>What the reference follows; a reference with a digest is always pinned.</summary>
    public UpdateChannel Channel => HasDigest ? UpdateChannel.Pinned : Tag switch
    {
        "main" => UpdateChannel.Main,
        "latest" => UpdateChannel.Latest,
        _ when MinorTag().IsMatch(Tag) => UpdateChannel.Minor,
        _ => UpdateChannel.Pinned,
    };

    /// <summary>The configured reference, as compose resolves it: the tag the helper moves.</summary>
    public string Moving => $"{Repository}:{Tag}";

    /// <returns>Null for a reference that is empty, too long, an image id or not a reference at all.</returns>
    public static SystemImageReference? Parse(string? reference)
    {
        if (string.IsNullOrEmpty(reference) || reference.Length > MaxLength || reference.StartsWith("sha256:", StringComparison.Ordinal)
            || !ReferencePattern().IsMatch(reference))
        {
            return null;
        }

        var hasDigest = false;
        var at = reference.IndexOf('@', StringComparison.Ordinal);
        if (at >= 0)
        {
            hasDigest = true;
            reference = reference[..at];
        }

        // A ':' after the last '/' is a tag; one before it is a registry's port.
        var slash = reference.LastIndexOf('/');
        var colon = reference.LastIndexOf(':');
        return colon > slash
            ? new SystemImageReference(reference[..colon], reference[(colon + 1)..], hasDigest)
            : new SystemImageReference(reference, "latest", hasDigest);
    }

    /// <summary>True for a tag the aggregator may ask for: a release "X.Y.Z" or a full commit SHA.</summary>
    public static bool IsTargetTag(string tag) => VersionTag().IsMatch(tag) || CommitTag().IsMatch(tag);

    /// <summary>Whether the build <paramref name="target"/> belongs to what this reference follows.</summary>
    public bool Accepts(string target) => Channel switch
    {
        UpdateChannel.Main => CommitTag().IsMatch(target),
        UpdateChannel.Latest => VersionTag().IsMatch(target),
        UpdateChannel.Minor => VersionTag().IsMatch(target) && target.StartsWith(Tag + ".", StringComparison.Ordinal),
        _ => false,
    };

    [GeneratedRegex(@"^[a-z0-9][a-zA-Z0-9._/:@-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReferencePattern();

    [GeneratedRegex(@"^[0-9]+\.[0-9]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex MinorTag();

    [GeneratedRegex(@"^[0-9]+\.[0-9]+\.[0-9]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex VersionTag();

    [GeneratedRegex(@"^[0-9a-f]{40}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CommitTag();
}
