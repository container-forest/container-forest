using System.Reflection;
using ContainerForest.Aggregator.Api.Contracts;

namespace ContainerForest.Aggregator.Api.Endpoints;

internal static class InfoEndpoints
{
    /// <summary>The informational version without build metadata ("1.2.0+abc123" → "1.2.0"), as agents report theirs.</summary>
    internal static string Version { get; } = ReadVersion().Version;

    /// <summary>The commit in the build metadata ("1.2.0+abc123" → "abc123"), when the build had one (ADR-0027).</summary>
    internal static string? Revision { get; } = ReadVersion().Revision;

    public static IEndpointRouteBuilder MapInfoEndpoints(this IEndpointRouteBuilder app)
    {
        // Signed-in users only: the version tells an attacker which known issues apply.
        app.MapGet("/api/info", () => new AggregatorInfoResponse(Version, Revision))
            .WithName("GetAggregatorInfo")
            .WithTags("Account")
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        return app;
    }

    private static (string Version, string? Revision) ReadVersion()
    {
        var assembly = typeof(InfoEndpoints).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString()
            ?? "0.0.0";
        var metadata = version.IndexOf('+', StringComparison.Ordinal);
        if (metadata < 0)
        {
            return (version, null);
        }

        // Only a full commit hash: a local build has none, or other metadata.
        var revision = version[(metadata + 1)..];
        return (version[..metadata], System.Text.RegularExpressions.Regex.IsMatch(revision, "^[0-9a-f]{40}\\z") ? revision : null);
    }
}
