using System.Buffers.Text;
using System.Security.Cryptography;
using ContainerForest.Cli.Configuration;
using ContainerForest.Cli.Login;

namespace ContainerForest.Cli.Access;

/// <summary>
/// The Cloudflare Access handoff (ADR-0025): opens the aggregator's <c>/api/cli/cloudflare-access</c> in the browser,
/// where the person passes Access, and waits on 127.0.0.1 for the browser's token, sealed to this process's key.
/// </summary>
internal sealed class BrowserAccessLogin(IBrowser browser, TextWriter error, TimeProvider time) : IAccessLogin
{
    /// <summary>Signing in to the identity provider may take a while; longer than this, the person has gone.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);

    public async Task<string> SignInAsync(Uri server, CancellationToken cancellationToken)
    {
        using var seal = new AccessTokenSeal();
        var state = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(24));
        using var signal = LoopbackSignal.Start(LoopbackSignal.AccessPath);

        var page = new Uri(
            server,
            $"api/cli/cloudflare-access?port={signal.Port}&state={state}&key={seal.PublicKey}");
        await error.WriteLineAsync($"{ServerUrl.ContextName(server)} is behind Cloudflare Access: sign in to it in the browser.");
        if (!browser.TryOpen(page))
        {
            await error.WriteLineAsync($"Open this page in a browser on this machine: {page}");
        }

        IReadOnlyDictionary<string, string> query;
        try
        {
            query = await signal.Received.WaitAsync(Timeout, time, cancellationToken);
        }
        catch (TimeoutException)
        {
            throw new CliException("Timed out waiting for the Cloudflare Access sign-in in the browser.", ExitCodes.Unauthenticated);
        }

        if (query.GetValueOrDefault("error") is { } failure)
        {
            throw new CliException(
                failure == "not-protected"
                    ? $"The aggregator got no Cloudflare Access token from the browser: {ServerUrl.ContextName(server)} answers the browser without Access."
                    : $"The Cloudflare Access sign-in failed: {failure}.",
                ExitCodes.Unauthenticated);
        }

        if (query.GetValueOrDefault("state") != state
            || query.GetValueOrDefault("token") is not { } sealedToken
            || seal.Open(sealedToken, state) is not { } token
            || token.Split('.').Length != 3)
        {
            throw new CliException("The browser brought back no usable Cloudflare Access token; try again.", ExitCodes.Unauthenticated);
        }

        await error.WriteLineAsync("Signed in to Cloudflare Access.");
        return token;
    }
}
