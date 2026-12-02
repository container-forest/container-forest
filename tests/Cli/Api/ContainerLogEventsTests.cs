using System.Text;
using ContainerForest.Cli.Api;
using ContainerForest.Cli.Api.Generated.Models;

namespace ContainerForest.Cli.Tests.Api;

public class ContainerLogEventsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Events_become_lines_dropped_counts_and_the_end()
    {
        const string body = """
            event: lines
            retry: 1000
            data: {"lines":[],"droppedLines":0}

            event: lines
            id: 1000
            data: {"lines":[{"at":"1970-01-01T00:00:01+00:00","stream":"Stderr","text":"warning"}],"droppedLines":3}

            event: something-new
            data: {"lines":[],"droppedLines":0}

            event: end
            id: 1000
            data: {"lines":[],"droppedLines":0}


            """;

        var events = await ContainerLogEvents.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(body)), Ct).ToListAsync(Ct);

        Assert.Equal([false, false, true], events.Select(e => e.End));
        var line = Assert.Single(events[1].Lines);
        Assert.Equal((LogStream.Stderr, "warning", DateTimeOffset.FromUnixTimeSeconds(1)), (line.Stream, line.Text, line.At));
        Assert.Equal(3, events[1].DroppedLines);
    }

    [Theory]
    [InlineData(501, null, true)]
    [InlineData(404, null, true)]
    [InlineData(404, "Container 'web' was not found.", false)]
    [InlineData(503, null, false)]
    public void Old_aggregators_and_agents_are_recognised(int status, string? detail, bool unsupported)
    {
        Assert.Equal(unsupported, ContainerLogEvents.IsUnsupported(new ServerProblemException(status, "x", detail)));
    }
}
