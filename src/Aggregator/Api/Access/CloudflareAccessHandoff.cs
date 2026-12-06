using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace ContainerForest.Aggregator.Api.Access;

/// <summary>
/// Hands the browser's Cloudflare Access token to the CLI waiting on 127.0.0.1 (ADR-0025): the token is sealed to the
/// CLI's ephemeral P-256 key, so the redirect URL, which browsers, proxies and Cloudflare may record, holds only
/// ciphertext. The CLI's <c>AccessTokenSeal</c> opens it; the two must stay byte-compatible.
/// </summary>
internal static class CloudflareAccessHandoff
{
    /// <summary>The header Access adds to every request it lets through to the origin.</summary>
    public const string AssertionHeader = "Cf-Access-Jwt-Assertion";

    private static readonly byte[] KeyInfo = "container-forest cloudflare-access v1"u8.ToArray();

    private const int NonceSize = 12;
    private const int TagSize = 16;

    /// <summary>Longer than any Access token seen; a limit keeps the redirect URL within what browsers accept.</summary>
    public const int MaxTokenLength = 8192;

    /// <summary>
    /// Seals <paramref name="token"/> to the CLI's public key, binding it to <paramref name="state"/>:
    /// <c>base64url(ephemeral public key) "." base64url(nonce ‖ ciphertext ‖ tag)</c>.
    /// </summary>
    /// <param name="recipientKey">The CLI's public key: SubjectPublicKeyInfo, base64url.</param>
    /// <returns>Null when the key isn't a P-256 public key.</returns>
    public static string? Seal(string token, string recipientKey, string state)
    {
        using var recipient = ImportRecipient(recipientKey);
        if (recipient is null)
        {
            return null;
        }

        using var ephemeral = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var secret = ephemeral.DeriveRawSecretAgreement(recipient.PublicKey);
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, salt: [], info: KeyInfo);
        CryptographicOperations.ZeroMemory(secret);

        var plaintext = Encoding.UTF8.GetBytes(token);
        var sealedBytes = new byte[NonceSize + plaintext.Length + TagSize];
        var nonce = sealedBytes.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using (var aes = new AesGcm(key, TagSize))
        {
            aes.Encrypt(
                nonce,
                plaintext,
                sealedBytes.AsSpan(NonceSize, plaintext.Length),
                sealedBytes.AsSpan(NonceSize + plaintext.Length),
                Encoding.UTF8.GetBytes(state));
        }

        CryptographicOperations.ZeroMemory(key);
        return Base64Url.EncodeToString(ephemeral.ExportSubjectPublicKeyInfo()) + "." + Base64Url.EncodeToString(sealedBytes);
    }

    /// <summary>Whether a value looks like a JWT: three base64url parts, within the length limit.</summary>
    public static bool LooksLikeJwt(string? value) =>
        value is { Length: > 0 and <= MaxTokenLength }
        && value.Split('.') is [{ Length: > 0 } header, { Length: > 0 } payload, { Length: > 0 } signature]
        && Base64Url.IsValid(header) && Base64Url.IsValid(payload) && Base64Url.IsValid(signature);

    private static ECDiffieHellman? ImportRecipient(string recipientKey)
    {
        if (recipientKey.Length > 512 || !Base64Url.IsValid(recipientKey))
        {
            return null;
        }

        var recipient = ECDiffieHellman.Create();
        try
        {
            recipient.ImportSubjectPublicKeyInfo(Base64Url.DecodeFromChars(recipientKey), out _);
            if (recipient.KeySize == 256 && recipient.ExportParameters(false).Curve.Oid.Value == ECCurve.NamedCurves.nistP256.Oid.Value)
            {
                return recipient;
            }
        }
        catch (CryptographicException)
        {
        }

        recipient.Dispose();
        return null;
    }
}
