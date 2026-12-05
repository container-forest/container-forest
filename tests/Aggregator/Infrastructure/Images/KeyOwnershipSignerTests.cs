using System.Diagnostics;
using System.Text;
using ContainerForest.Aggregator.Domain.Access;
using ContainerForest.Aggregator.Infrastructure.Deployments;
using ContainerForest.Aggregator.Infrastructure.Images;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ContainerForest.Aggregator.Infrastructure.Tests.Images;

/// <summary>A git server's key ownership token, signed with the real ssh-keygen and checked as Gitea checks it.</summary>
public sealed class KeyOwnershipSignerTests : IDisposable
{
    private const string Token = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private readonly string root = Path.Combine(Path.GetTempPath(), $"cf-own-{Guid.NewGuid():N}");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Signature_verifies_for_the_exact_token_in_the_gitea_namespace_only()
    {
        Deployments.SshKeygen.Require();
        var options = Options.Create(new SignatureOptions());
        var key = await new SshKeygenKeyGenerator(options).GenerateAsync("container-forest", Ct);

        var armored = await new SshKeygenKeyOwnershipSigner(options).SignAsync(key.PrivateKey, Token, Ct);

        Assert.StartsWith("-----BEGIN SSH SIGNATURE-----", armored, StringComparison.Ordinal);
        Assert.True(SshSignature.TryParse(armored, out var signature));
        Assert.Equal(SshSignature.GiteaNamespace, signature.Namespace);
        Assert.True(Verify(key.PublicKey, armored, "gitea", Token));
        Assert.False(Verify(key.PublicKey, armored, "gitea", Token + "\n"));
        Assert.False(Verify(key.PublicKey, armored, "git", Token));

        // What the aggregator itself checks for a commit: a token signature never passes as one.
        var verifier = new SshKeygenSignatureVerifier(options, NullLogger<SshKeygenSignatureVerifier>.Instance);
        Assert.False(await verifier.VerifyAsync(SshPublicKey.Parse(key.PublicKey), signature, Encoding.ASCII.GetBytes(Token), Ct));
    }

    /// <summary><c>ssh-keygen -Y verify</c> with the key as the only allowed signer, as Gitea and Forgejo check it.</summary>
    private bool Verify(string publicKey, string armored, string @namespace, string data)
    {
        Directory.CreateDirectory(root);
        var allowedSigners = Path.Combine(root, "allowed_signers");
        var signatureFile = Path.Combine(root, "token.sig");
        File.WriteAllText(allowedSigners, $"forest {publicKey}\n");
        File.WriteAllText(signatureFile, armored);

        var info = new ProcessStartInfo("ssh-keygen")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { "-Y", "verify", "-f", allowedSigners, "-I", "forest", "-n", @namespace, "-s", signatureFile })
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!;
        process.StandardInput.Write(data);
        process.StandardInput.Close();
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0;
    }
}
