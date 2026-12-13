using System.Reflection;

namespace ContainerForest.Cli;

internal static class CliVersion
{
    /// <summary>The release version from Directory.Build.props, e.g. "0.8.0".</summary>
    public static string Current { get; } =
        typeof(CliVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";

    /// <summary>A release version: "0.24.0" or "v0.24.0", three numbers, nothing else; null otherwise.</summary>
    public static Version? Parse(string? text)
    {
        var plain = text?.Trim();
        if (plain is { Length: > 1 } && plain[0] is 'v' or 'V')
        {
            plain = plain[1..];
        }

        return plain is not null && plain.Split('.').Length == 3 && Version.TryParse(plain, out var version) ? version : null;
    }

    /// <summary>The release tag of a version, e.g. "v0.24.0".</summary>
    public static string Tag(Version version) => $"v{version.ToString(3)}";
}
