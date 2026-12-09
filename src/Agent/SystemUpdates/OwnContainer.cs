using System.Text.RegularExpressions;

namespace ContainerForest.Agent.SystemUpdates;

/// <summary>
/// Finds the id of the container the agent runs in. Docker bind-mounts the container's own hostname, hosts and
/// resolv.conf files from <c>…/containers/&lt;id&gt;/</c> (rootless Docker too), so the id is in /proc/self/mountinfo;
/// the hostname cannot be used, since the agent's compose file sets it.
/// </summary>
public static partial class OwnContainer
{
    public const string MountInfoPath = "/proc/self/mountinfo";

    /// <returns>Null outside a container, or where the mount table does not tell.</returns>
    public static string? FindId(string mountInfoPath = MountInfoPath)
    {
        try
        {
            return File.Exists(mountInfoPath) ? Parse(File.ReadAllText(mountInfoPath)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The id in the mount table's entry for /etc/hostname. Only that entry counts: with the host's root mounted
    /// (rslave), the table also lists other containers' files under /host.
    /// </summary>
    public static string? Parse(string mountInfo)
    {
        foreach (var line in mountInfo.Split('\n'))
        {
            var match = ContainerPath().Match(line);
            if (!match.Success)
            {
                continue;
            }

            // Field 5 is the mount point; the file Docker mounts for /etc/hostname is the container's own.
            var fields = line.Split(' ');
            if (fields.Length > 4 && fields[4] == "/etc/hostname")
            {
                return match.Groups["id"].Value;
            }
        }

        return null;
    }

    [GeneratedRegex(@"/containers/(?<id>[0-9a-f]{64})/", RegexOptions.CultureInvariant)]
    private static partial Regex ContainerPath();
}

/// <summary>Finds the agent's own container; a separate service so tests can name one.</summary>
public class OwnContainerLocator
{
    public virtual string? FindId() => OwnContainer.FindId();
}
