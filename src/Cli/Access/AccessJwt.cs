using System.Buffers.Text;
using System.Text.Json;

namespace ContainerForest.Cli.Access;

/// <summary>
/// Reads an Access token's expiry from its payload, without checking the signature: only to know when to fetch a new
/// one. Cloudflare checks the token, and the aggregator checks forest's own.
/// </summary>
internal static class AccessJwt
{
    /// <summary>Fetch a new token this long before the old one expires, so it doesn't expire on the way.</summary>
    public static readonly TimeSpan Margin = TimeSpan.FromSeconds(30);

    /// <summary>When the token expires; null when it isn't a JWT with an <c>exp</c> claim.</summary>
    public static DateTimeOffset? ExpiresAt(string token)
    {
        try
        {
            if (token.Split('.') is not [_, var payload, _])
            {
                return null;
            }

            using var document = JsonDocument.Parse(Base64Url.DecodeFromChars(payload));
            return document.RootElement.ValueKind == JsonValueKind.Object
                   && document.RootElement.TryGetProperty("exp", out var exp)
                   && exp.TryGetInt64(out var seconds)
                ? DateTimeOffset.FromUnixTimeSeconds(seconds)
                : null;
        }
        catch (Exception exception) when (exception is FormatException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Whether the token is a JWT that is still good for a while; a token without an expiry counts as good.</summary>
    public static bool IsFresh(string token, DateTimeOffset now) =>
        token.Split('.').Length == 3 && (ExpiresAt(token) is not { } expires || expires - Margin > now);
}
