using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ContainerForest.Cli.Login;

/// <summary>
/// Listens on 127.0.0.1 for the browser coming back to the CLI. From the approval page (ADR-0008, path <c>/done</c>)
/// it only makes the CLI ask for its token at once instead of on its next poll: the request carries no secret, and
/// whoever else on the machine calls the port at most makes the CLI poll early. From the Cloudflare Access handoff
/// (ADR-0025, path <c>/access</c>) it carries a token sealed to a key only this process has.
/// </summary>
internal sealed class LoopbackSignal : IDisposable
{
    public const string DonePath = "/done";
    public const string AccessPath = "/access";

    private readonly string path;
    private readonly TcpListener listener;
    private readonly CancellationTokenSource stopping = new();
    private readonly TaskCompletionSource<IReadOnlyDictionary<string, string>> received =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private LoopbackSignal(TcpListener listener, string path)
    {
        this.listener = listener;
        this.path = path;
        _ = AcceptAsync();
    }

    /// <summary>The port the page sends the browser to.</summary>
    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    /// <summary>The query of the first request to the path, when the browser comes back.</summary>
    public Task<IReadOnlyDictionary<string, string>> Received => received.Task;

    /// <summary>Completes with "approved" or "denied" when the browser comes back from the approval page.</summary>
    public Task<string> Decision => Received.ContinueWith(
        query => query.Result.GetValueOrDefault("result") == "denied" ? "denied" : "approved",
        CancellationToken.None,
        TaskContinuationOptions.ExecuteSynchronously | TaskContinuationOptions.OnlyOnRanToCompletion,
        TaskScheduler.Default);

    public static LoopbackSignal Start(string path = DonePath)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return new LoopbackSignal(listener, path);
    }

    public void Dispose()
    {
        stopping.Cancel();
        listener.Stop();
        stopping.Dispose();
    }

    private async Task AcceptAsync()
    {
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync(stopping.Token);
                await AnswerAsync(client);
            }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }
            catch (IOException)
            {
                // A broken connection from the browser; keep listening.
            }
        }
    }

    private async Task AnswerAsync(TcpClient client)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        await using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);

        // "GET /done?result=approved HTTP/1.1"; the headers that follow do not matter.
        var requestLine = await reader.ReadLineAsync(timeout.Token) ?? "";
        var target = requestLine.Split(' ') is [_, var requested, ..] ? requested : "";
        var isDone = target == path || target.StartsWith(path + "?", StringComparison.Ordinal);

        var body = isDone
            ? "<!doctype html><meta charset=utf-8><title>forest</title><p>Done. You can close this tab and return to the terminal."
            : "<!doctype html><meta charset=utf-8><title>forest</title><p>Not found.";
        var response =
            $"HTTP/1.1 {(isDone ? "200 OK" : "404 Not Found")}\r\n" +
            "Content-Type: text/html; charset=utf-8\r\n" +
            "Cache-Control: no-store\r\n" +
            "Connection: close\r\n" +
            $"Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n" + body;
        await stream.WriteAsync(Encoding.UTF8.GetBytes(response), timeout.Token);

        if (isDone)
        {
            received.TrySetResult(ParseQuery(target));
        }
    }

    private static Dictionary<string, string> ParseQuery(string target)
    {
        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        var start = target.IndexOf('?', StringComparison.Ordinal);
        if (start < 0)
        {
            return query;
        }

        foreach (var pair in target[(start + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var (name, value) = pair.IndexOf('=', StringComparison.Ordinal) is var equals and >= 0
                ? (pair[..equals], pair[(equals + 1)..])
                : (pair, "");
            query.TryAdd(Uri.UnescapeDataString(name), Uri.UnescapeDataString(value.Replace('+', ' ')));
        }

        return query;
    }
}
