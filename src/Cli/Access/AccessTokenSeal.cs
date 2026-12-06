using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace ContainerForest.Cli.Access;

/// <summary>
/// The CLI's half of the Cloudflare Access handoff (ADR-0025): an ephemeral P-256 key whose public part goes to the
/// aggregator, and opening what the aggregator sealed to it. Byte-compatible with the aggregator's
/// <c>CloudflareAccessHandoff.Seal</c>: ECDH, HKDF-SHA256, AES-GCM with the state as associated data.
/// </summary>
internal sealed class AccessTokenSeal : IDisposable
{
    private static readonly byte[] KeyInfo = "container-forest cloudflare-access v1"u8.ToArray();

    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly ECDiffieHellman key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>The public key for the aggregator: SubjectPublicKeyInfo, base64url.</summary>
    public string PublicKey => Base64Url.EncodeToString(key.ExportSubjectPublicKeyInfo());

    /// <summary>The token sealed for this key and state; null when it wasn't (tampered with, or another state).</summary>
    public string? Open(string sealedToken, string state)
    {
        try
        {
            if (sealedToken.Split('.') is not [var senderText, var bodyText])
            {
                return null;
            }

            var body = Base64Url.DecodeFromChars(bodyText);
            if (body.Length < NonceSize + TagSize)
            {
                return null;
            }

            using var sender = ECDiffieHellman.Create();
            sender.ImportSubjectPublicKeyInfo(Base64Url.DecodeFromChars(senderText), out _);
            var secret = key.DeriveRawSecretAgreement(sender.PublicKey);
            var aesKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, salt: [], info: KeyInfo);
            CryptographicOperations.ZeroMemory(secret);

            var plaintext = new byte[body.Length - NonceSize - TagSize];
            using (var aes = new AesGcm(aesKey, TagSize))
            {
                aes.Decrypt(
                    body.AsSpan(0, NonceSize),
                    body.AsSpan(NonceSize, plaintext.Length),
                    body.AsSpan(NonceSize + plaintext.Length),
                    plaintext,
                    Encoding.UTF8.GetBytes(state));
            }

            CryptographicOperations.ZeroMemory(aesKey);
            return Encoding.UTF8.GetString(plaintext);
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    public void Dispose() => key.Dispose();
}
