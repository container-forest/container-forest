using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using ContainerForest.Cli.Api.Generated.Models;

namespace ContainerForest.Cli.Api;

/// <summary>One event of a followed log.</summary>
/// <param name="End">The container's log ended: it stopped.</param>
/// <param name="DroppedLines">Lines skipped just before <paramref name="Lines"/>: the container wrote faster than a follow sends.</param>
public sealed record ContainerLogEvent(IReadOnlyList<ContainerLogLineResponse> Lines, long DroppedLines, bool End);

/// <summary>
/// Reads the server-sent events of <c>GET …/logs/follow</c>. Kiota doesn't read event streams, so the data of each
/// event is parsed here, into the same models the one-shot log uses.
/// </summary>
public static class ContainerLogEvents
{
    /// <summary>The aggregator or the agent is too old to follow: the caller polls instead.</summary>
    public static bool IsUnsupported(ServerProblemException exception) =>
        exception.Status == 501 || (exception.Status == 404 && exception.Detail is null);

    public static async IAsyncEnumerable<ContainerLogEvent> ReadAsync(
        Stream stream, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var item in SseParser.Create(stream).EnumerateAsync(cancellationToken))
        {
            var data = JsonSerializer.Deserialize(item.Data, ContainerLogEventsJsonContext.Default.EventData);
            if (data is null)
            {
                continue;
            }

            var end = item.EventType == "end";
            if (item.EventType is not ("lines" or "end"))
            {
                // A newer aggregator may add events; this CLI doesn't know them.
                continue;
            }

            yield return new ContainerLogEvent(data.Lines.Select(ToLine).ToList(), data.DroppedLines, end);
        }
    }

    private static ContainerLogLineResponse ToLine(LineData line) => new()
    {
        At = line.At,
        Stream = line.Stream == "Stderr" ? LogStream.Stderr : LogStream.Stdout,
        Text = line.Text,
    };

    internal sealed record EventData(List<LineData> Lines, long DroppedLines);

    internal sealed record LineData(DateTimeOffset? At, string? Stream, string? Text);
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(ContainerLogEvents.EventData))]
internal sealed partial class ContainerLogEventsJsonContext : JsonSerializerContext;
