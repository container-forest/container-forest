using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Audit;
using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Domain.Access;
using ContainerForest.Aggregator.Domain.Audit;

namespace ContainerForest.Aggregator.Api.Access;

/// <summary>What every successful sign-in does once the session has started, whatever the method.</summary>
internal sealed class SignInRecorder(IUserRepository users, IUnitOfWork unitOfWork, IAuditTrail audit, TimeProvider time)
{
    /// <summary>
    /// Saves the time on the user, for the users list, and records the sign-in; the request has no session yet, so the
    /// user is named explicitly.
    /// </summary>
    /// <param name="details">How exactly, for the audit log.</param>
    public async Task RecordAsync(User user, SignInMethod method, string details, CancellationToken cancellationToken)
    {
        var tracked = await users.GetAsync(user.Id, cancellationToken);
        tracked.RecordSignIn(time.GetUtcNow(), method);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await audit.RecordAsync(
            AuditAction.SignedIn, AuditOutcome.Succeeded, new UserAuditTarget(user.Id, user.UserName), details, cancellationToken,
            new AuditPerson(user.Id, user.UserName, AuditChannel.Panel));
    }
}
