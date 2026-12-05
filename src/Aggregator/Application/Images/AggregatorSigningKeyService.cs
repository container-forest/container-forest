using System.Text.RegularExpressions;
using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Audit;
using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Domain.Access;
using ContainerForest.Aggregator.Domain.Audit;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Images;

namespace ContainerForest.Aggregator.Application.Images;

/// <summary>
/// The aggregator's own signing key for update commits (ADR-0015, item 6): created when first needed, shown to
/// administrators so they can add it to git servers, and rotated by them. It never endorses content.
/// </summary>
public sealed partial class AggregatorSigningKeyService(
    CurrentActor currentActor,
    IAggregatorSigningKeyRepository keys,
    ISshKeyGenerator generator,
    IKeyOwnershipSigner ownershipSigner,
    ISecretProtector protector,
    ImageUpdateLocks locks,
    IUnitOfWork unitOfWork,
    IAuditTrail audit,
    TimeProvider time)
{
    public const string KeyComment = "container-forest";

    /// <summary>The active key and the retired ones, newest first; nothing is created by looking.</summary>
    public async Task<IReadOnlyList<AggregatorSigningKey>> ListAsync(CancellationToken cancellationToken)
    {
        await currentActor.GetAdministratorAsync(cancellationToken);
        return await keys.ListAsync(cancellationToken);
    }

    /// <summary>Replaces the active key with a new one; commits signed before stay endorsed by their records.</summary>
    public Task<AggregatorSigningKey> RotateAsync(CancellationToken cancellationToken)
    {
        var draft = new AuditDraft(AuditAction.AggregatorSigningKeyRotated, new SettingsAuditTarget("SigningKey"));
        return audit.RunAsync(draft, async () =>
        {
            await currentActor.GetAdministratorAsync(cancellationToken);
            await locks.SigningKey.WaitAsync(cancellationToken);
            try
            {
                var now = time.GetUtcNow();
                (await keys.FindActiveAsync(cancellationToken))?.Retire(now);
                var key = await GenerateAsync(now, cancellationToken);
                draft.Details = key.Fingerprint;
                await unitOfWork.SaveChangesAsync(cancellationToken);
                return key;
            }
            finally
            {
                locks.SigningKey.Release();
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Signs a git server's SSH key ownership token with the active key (created first when there is none), so an
    /// administrator can mark the key verified on Gitea or Forgejo. The namespace is always <c>gitea</c>, never git's,
    /// and only a token that looks like one is signed, so this is not a general signing oracle.
    /// </summary>
    /// <exception cref="DomainValidationException">The token is not 8 to 128 letters and digits.</exception>
    public Task<VerificationSignature> SignVerificationTokenAsync(string? token, CancellationToken cancellationToken)
    {
        var draft = new AuditDraft(AuditAction.AggregatorSigningKeyTokenSigned, new SettingsAuditTarget("SigningKey"));
        return audit.RunAsync(draft, async () =>
        {
            await currentActor.GetAdministratorAsync(cancellationToken);
            var trimmed = token?.Trim() ?? "";
            if (!VerificationToken().IsMatch(trimmed))
            {
                throw new DomainValidationException(
                    "The verification token must be 8 to 128 letters and digits, as the git server shows it.");
            }

            var (key, privateKey) = await GetActiveAsync(cancellationToken);
            draft.Details = key.Fingerprint;
            var signature = await ownershipSigner.SignAsync(privateKey, trimmed, cancellationToken);
            return new VerificationSignature(key, SshSignature.GiteaNamespace, signature);
        }, cancellationToken);
    }

    /// <summary>The active key with its private part decrypted, created first when there is none. For the update pipeline.</summary>
    /// <exception cref="ImagePolicyException">The stored key cannot be decrypted.</exception>
    public async Task<(AggregatorSigningKey Key, string PrivateKey)> GetActiveAsync(CancellationToken cancellationToken)
    {
        await locks.SigningKey.WaitAsync(cancellationToken);
        try
        {
            var key = await keys.FindActiveAsync(cancellationToken);
            if (key is null)
            {
                key = await GenerateAsync(time.GetUtcNow(), cancellationToken);
                await unitOfWork.SaveChangesAsync(cancellationToken);
            }

            try
            {
                return (key, protector.Unprotect(SecretPurpose.AggregatorSigningKey, key.ProtectedPrivateKey));
            }
            catch (SecretUnreadableException)
            {
                throw new ImagePolicyException(
                    "The aggregator's signing key cannot be decrypted (its key ring was lost); an administrator rotates it.");
            }
        }
        finally
        {
            locks.SigningKey.Release();
        }
    }

    // Gitea's token is 64 hex digits; letters and digits only keep the endpoint from signing arbitrary data.
    [GeneratedRegex(@"\A[A-Za-z0-9]{8,128}\z")]
    private static partial Regex VerificationToken();

    private async Task<AggregatorSigningKey> GenerateAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var generated = await generator.GenerateAsync(KeyComment, cancellationToken);
        var fingerprint = SshPublicKey.Parse(generated.PublicKey).Fingerprint;
        var key = AggregatorSigningKey.Create(
            protector.Protect(SecretPurpose.AggregatorSigningKey, generated.PrivateKey), generated.PublicKey, fingerprint, now);
        keys.Add(key);
        return key;
    }
}

/// <param name="Namespace">The SSH signature namespace, always <c>gitea</c>.</param>
/// <param name="Signature">The armored "-----BEGIN SSH SIGNATURE-----" block to paste into the git server.</param>
public sealed record VerificationSignature(AggregatorSigningKey Key, string Namespace, string Signature);
