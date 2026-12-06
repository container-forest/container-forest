using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Audit;
using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Application.Environments;
using ContainerForest.Aggregator.Application.Notifications;
using ContainerForest.Aggregator.Application.Settings;
using ContainerForest.Aggregator.Domain.Access;
using ContainerForest.Aggregator.Domain.Audit;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Notifications;
using ContainerForest.Aggregator.Domain.Secrets;

namespace ContainerForest.Aggregator.Application.Secrets;

/// <param name="EnvironmentName">The environment of a key for one environment; null for a key of every environment.</param>
/// <param name="CanRemove">The current user may remove it.</param>
public sealed record RecoveryKeySummary(
    RecoveryKeyId Id,
    string Name,
    string Recipient,
    EnvironmentId? EnvironmentId,
    string? EnvironmentName,
    string? Description,
    string CreatedBy,
    DateTimeOffset CreatedAt,
    string? RemovedBy,
    DateTimeOffset? RemovedAt,
    bool CanRemove);

/// <param name="EnvironmentId">Null for a key of every environment.</param>
public sealed record RecoveryKeyRegistration(string Name, string Recipient, EnvironmentId? EnvironmentId, string? Description, string? Confirmation);

/// <summary>
/// The register of recovery keys (ADR-0024 point 1): administrators register and remove any, an environment's
/// administrators those of their environment. Everyone signed in lists the keys of the environments they see, since
/// the CLI writes them into rules. A session needs a fresh identity confirmation to change the register.
/// </summary>
public sealed class RecoveryKeyService(
    CurrentActor currentActor,
    IdentityConfirmations confirmations,
    EnvironmentAdministration administration,
    IEnvironmentRepository environments,
    IRoleAssignmentRepository roleAssignments,
    IRecoveryKeyRepository keys,
    IAgeKeyRepository ageKeys,
    IUnitOfWork unitOfWork,
    IAuditTrail audit,
    ISystemNotifier notifier,
    TimeProvider time)
{
    /// <summary>The keys of every environment and of the environments the user sees, removed ones included.</summary>
    public async Task<IReadOnlyList<RecoveryKeySummary>> ListAsync(CancellationToken cancellationToken)
    {
        var actor = await currentActor.GetAsync(cancellationToken);
        var assignments = await roleAssignments.ListForUserAsync(actor.Id, cancellationToken);
        var visible = (await environments.ListAsync(cancellationToken)).Where(e => AccessPolicy.CanSee(actor, e, assignments)).ToList();
        var names = visible.ToDictionary(e => e.Id, e => e.Name.ToString());
        return (await keys.ListAsync(cancellationToken))
            .Where(k => k.EnvironmentId is null || names.ContainsKey(k.EnvironmentId.Value))
            .Select(k => Summary(k, names, k.IsRemoved ? false : k.EnvironmentId is { } id
                ? EnvironmentAdministration.CanAdminister(actor, visible.First(e => e.Id == id), assignments)
                : actor.IsAdmin && !actor.Scope.IsReadOnly))
            .ToList();
    }

    /// <exception cref="DomainConflictException">A key in use has the name or the public key already.</exception>
    public Task<RecoveryKeySummary> RegisterAsync(RecoveryKeyRegistration registration, CancellationToken cancellationToken)
    {
        var draft = new AuditDraft(AuditAction.RecoveryKeyRegistered);
        return audit.RunAsync(draft, async () =>
        {
            var (actor, environmentName) = await AuthorizeAsync(registration.EnvironmentId, cancellationToken);
            draft.Target = Target(registration.EnvironmentId, environmentName);
            Confirm(registration.Confirmation, actor);

            var key = RecoveryKey.Create(
                registration.Name, registration.Recipient, registration.EnvironmentId, registration.Description, actor.Id, actor.UserName,
                time.GetUtcNow());
            draft.Details = $"{key.Name} {key.Recipient}";
            if (await keys.FindActiveByNameAsync(key.Name, cancellationToken) is not null)
            {
                throw new DomainConflictException($"A recovery key named '{key.Name}' is registered already.");
            }

            if (await keys.FindActiveByRecipientAsync(key.Recipient, cancellationToken) is { } same)
            {
                throw new DomainConflictException($"This public key is registered already, as '{same.Name}'.");
            }

            if ((await ageKeys.FindByRecipientsAsync([key.Recipient], cancellationToken)).Count > 0)
            {
                throw new DomainValidationException("This is the public key of one of the aggregator's own age keys, not a recovery key.");
            }

            keys.Add(key);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await notifier.NotifyAsync(
                NotificationEventKinds.AccountSecurityChanged,
                $"Recovery key '{key.Name}' registered for {(environmentName is null ? "every environment" : $"environment {environmentName}")} " +
                $"by {actor.UserName}: whoever holds it can read the secrets encrypted for it");
            return Summary(key, environmentName is null ? [] : new() { [key.EnvironmentId!.Value] = environmentName }, canRemove: true);
        }, cancellationToken);
    }

    /// <summary>
    /// Takes the key out of the register (ADR-0024 point 6): rules and re-encryption drop it from now on, but it still
    /// reads every file in git it was a recipient of.
    /// </summary>
    public Task RemoveAsync(RecoveryKeyId id, string? confirmation, CancellationToken cancellationToken)
    {
        var draft = new AuditDraft(AuditAction.RecoveryKeyRemoved);
        return audit.RunAsync(draft, async () =>
        {
            var key = await keys.FindAsync(id, cancellationToken) ?? throw new NotFoundException("Recovery key", id);
            var (actor, environmentName) = await AuthorizeAsync(key.EnvironmentId, cancellationToken);
            draft.Target = Target(key.EnvironmentId, environmentName);
            draft.Details = $"{key.Name} {key.Recipient}";
            Confirm(confirmation, actor);

            key.Remove(actor.Id, actor.UserName, time.GetUtcNow());
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await notifier.NotifyAsync(
                NotificationEventKinds.AccountSecurityChanged,
                $"Recovery key '{key.Name}' removed by {actor.UserName}; it still reads what was encrypted for it, so change those secrets");
        }, cancellationToken);
    }

    private async Task<(Actor Actor, string? EnvironmentName)> AuthorizeAsync(EnvironmentId? environmentId, CancellationToken cancellationToken)
    {
        if (environmentId is { } id)
        {
            var (environmentActor, environment) = await administration.GetAsync(id, cancellationToken);
            return (environmentActor, environment.Name.ToString());
        }

        var actor = await currentActor.GetAsync(cancellationToken);
        return actor.IsAdmin && !actor.Scope.IsReadOnly
            ? (actor, null)
            : throw new AccessDeniedException("Only administrators register and remove recovery keys of every environment.");
    }

    // A stolen session must not add a key that reads every secret; a token has no way to confirm and is checked by its scope.
    private void Confirm(string? confirmation, Actor actor)
    {
        if (currentActor.ApiTokenId is null)
        {
            confirmations.Require(confirmation, actor.Id);
        }
    }

    private static AuditTarget Target(EnvironmentId? environmentId, string? environmentName) =>
        environmentId is { } id ? new EnvironmentAuditTarget(id, environmentName ?? id.ToString()) : new SettingsAuditTarget("RecoveryKeys");

    private static RecoveryKeySummary Summary(RecoveryKey key, Dictionary<EnvironmentId, string> names, bool canRemove) =>
        new(
            key.Id,
            key.Name,
            key.Recipient,
            key.EnvironmentId,
            key.EnvironmentId is { } id ? names.GetValueOrDefault(id) : null,
            key.Description,
            key.CreatedByName,
            key.CreatedAt,
            key.RemovedByName,
            key.RemovedAt,
            canRemove);
}
