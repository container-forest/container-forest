using System.Reflection;
using ContainerForest.Aggregator.Api.Contracts;

namespace ContainerForest.Aggregator.Api.Endpoints;

internal static class InfoEndpoints
{
    /// <summary>The informational version without build metadata ("1.2.0+abc123" → "1.2.0"), as agents report theirs.</summary>
    internal static string Version { get; } = ReadVersion();

    public static IEndpointRouteBuilder MapInfoEndpoints(this IEndpointRouteBuilder app)
    {
        // Signed-in users only: the version tells an attacker which known issues apply.
        app.MapGet("/api/info", () => new AggregatorInfoResponse(Version))
            .WithName("GetAggregatorInfo")
            .WithTags("Account")
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        return app;
    }

    private static string ReadVersion()
    {
        var assembly = typeof(InfoEndpoints).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString()
            ?? "0.0.0";
        var metadata = version.IndexOf('+', StringComparison.Ordinal);
        return metadata < 0 ? version : version[..metadata];
    }
}
