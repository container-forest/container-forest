using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace ContainerForest.Cli.Updates;

/// <summary>
/// Release files are trusted through <c>SHA256SUMS</c>, which CI signs with the project's ECDSA P-256 key
/// (<c>SHA256SUMS.sig</c>, a DER signature as <c>openssl dgst -sha256 -sign</c> writes it). The public key is built
/// into the CLI (<c>cli-release-key.pem</c>), so a release changed on GitHub after the fact is refused (ADR-0029).
/// </summary>
internal static class ReleaseSignature
{
    /// <summary>The keys built into this CLI: PEM public keys; more than one while a key is being rotated.</summary>
    public static IReadOnlyList<string> BuiltInKeys { get; } = [ReadResource("cli-release-key.pem")];

    /// <returns>Whether one of the keys signed the data.</returns>
    public static bool Verify(byte[] data, byte[] signature, IReadOnlyList<string> publicKeys)
    {
        foreach (var pem in publicKeys)
        {
            using var key = ECDsa.Create();
            key.ImportFromPem(pem);
            if (key.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The SHA-256 of a file in a <c>sha256sum</c> listing ("&lt;hex&gt;  &lt;name&gt;", or "&lt;hex&gt; *&lt;name&gt;"); null when the
    /// listing doesn't name it.
    /// </summary>
    public static string? HashOf(string sums, string fileName)
    {
        foreach (var line in sums.Split('\n'))
        {
            var parts = line.TrimEnd('\r').Split(' ', 2);
            if (parts.Length == 2 && parts[0].Length == 64 && parts[1].TrimStart(' ', '*') == fileName)
            {
                return parts[0].ToLowerInvariant();
            }
        }

        return null;
    }

    private static string ReadResource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"ContainerForest.Cli.Updates.{name}")
            ?? throw new InvalidOperationException($"The CLI was built without {name}.");
        using var reader = new StreamReader(stream, Encoding.ASCII);
        return reader.ReadToEnd();
    }
}
