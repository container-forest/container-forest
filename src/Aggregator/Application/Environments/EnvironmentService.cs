using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Application.Audit;
using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Application.Stacks;
using ContainerForest.Aggregator.Domain.Access;
using ContainerForest.Aggregator.Domain.Audit;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Environments;

namespace ContainerForest.Aggregator.Application.Environments;

public sealed record EnrollmentToken(string Token, DateTimeOffset ExpiresAt);

public sealed record EnvironmentCreated(EnvironmentId Id, string Name, EnrollmentToken EnrollmentToken, string Slug = "");

/// <param name="Role">
/// The user's role on the environment as a whole; null when the user sees it only through stack roles.
/// Administrators get null too and rely on <see cref="User.IsAdmin"/>.
/// </param>
/// <param name="EnrollmentTokenExpiresAt">
/// Until when an issued enrollment token can still be used; null when there is none. Shown to those who administer the
/// environment only.
/// </param>
/// <param name="CanAdminister">
/// Whether the user administers the environment: an administrator, or its environment administrator (ADR-0012).
/// </param>
public sealed record EnvironmentSummary(
    EnvironmentId Id,
    string Name,
    string Slug,
    IReadOnlyList<string> FormerSlugs,
    bool IsPrivate,
    bool IsEnrolled,
    bool IsOnline,
    string? AgentHostname,
    string? AgentVersion,
    DateTimeOffset? LastSeenAt,
    Role? Role,
    DateTimeOffset? EnrollmentTokenExpiresAt = null,
    bool CanAdminister = false);

/// <summary>
/// Environments as the current user sees them; creating and removing environments (administrators only), changing them,
/// enrollment tokens and revoking agents (administrators and the environment's administrators), each recorded in the
/// audit log.
/// </summary>
public sealed class EnvironmentService(
    CurrentActor currentActor,
    EnvironmentAdministration administration,
    IEnvironmentRepository environments,
    IRoleAssignmentRepository roleAssignments,
    IStackRepository stacks,
    IUnitOfWork unitOfWork,
    IAgentChannel agents,
    IAuditTrail audit,
    TimeProvider time)
{
    public Task<EnvironmentCreated> CreateAsync(string name, bool isPrivate, CancellationToken cancellationToken) =>
        CreateAsync(name, slug: null, isPrivate, cancellationToken);

    /// <param name="slug">Null makes one from the name, with a number added when another environment has it.</param>
    public Task<EnvironmentCreated> CreateAsync(string name, string? slug, bool isPrivate, CancellationToken cancellationToken)
    {
        var draft = new AuditDraft(AuditAction.EnvironmentCreated, new EnvironmentAuditTarget(null, name.Trim())) { Details = isPrivate ? "Private" : "Public" };
        return audit.RunAsync(draft, async () =>
        {
            await currentActor.GetAdministratorAsync(cancellationToken);

            var now = time.GetUtcNow();
            var all = await environments.ListAsync(cancellationToken);
            var environment = DockerEnvironment.Create(
                name,
                isPrivate,
                now,
                slug ?? DockerEnvironment.UniqueSlug(
                    DockerEnvironment.SlugFrom(name), s => all.Any(e => e.Slug == s || e.FormerSlugs.Contains(s))));
            draft.Target = new EnvironmentAuditTarget(environment.Id, environment.Name);
            if (await environments.NameExistsAsync(environment.Name, cancellationToken))
            {
                throw new DomainConflictException($"Environment '{environment.Name}' already exists.");
            }

            ClaimSlug(environment, environment.Slug, all);

            var token = IssueToken(environment, now);
            environments.Add(environment);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return new EnvironmentCreated(environment.Id, environment.Name, token, environment.Slug);
        }, cancellationToken);
    }

    /// <summary>Issues a new enrollment token, e.g. to reinstall the agent. The previous token stops working.</summary>
    public Task<EnrollmentToken> IssueEnrollmentTokenAsync(EnvironmentId id, CancellationToken cancellationToken)
    {
        var draft = new AuditDraft(AuditAction.EnrollmentTokenIssued, new EnvironmentAuditTarget(id, id.ToString()));
        return audit.RunAsync(draft, async () =>
        {
            var (_, environment) = await administration.GetAsync(id, cancellationToken);
            draft.Target = new EnvironmentAuditTarget(environment.Id, environment.Name);
            var token = IssueToken(environment, time.GetUtcNow());
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return token;
        }, cancellationToken);
    }

    /// <summary>Renames the environment and makes it private or public.</summary>
    public Task<EnvironmentSummary> UpdateAsync(EnvironmentId id, string name, bool isPrivate, CancellationToken cancellationToken) =>
        UpdateAsync(id, name, slug: null, isPrivate, cancellationToken);

    /// <summary>Renames the environment, changes its slug (null keeps it) and makes it private or public.</summary>
    public Task<EnvironmentSummary> UpdateAsync(
        EnvironmentId id, string name, string? slug, bool isPrivate, CancellationToken cancellationToken)
    {
        var draft = new AuditDraft(AuditAction.EnvironmentUpdated, new EnvironmentAuditTarget(id, id.ToString()));
        return audit.RunAsync(draft, async () =>
        {
            var (admin, environment) = await administration.GetAsync(id, cancellationToken);
            draft.Target = new EnvironmentAuditTarget(environment.Id, environment.Name);
            draft.Details = slug is null || slug.Trim() == environment.Slug
                ? $"Name: {name.Trim()}, {(isPrivate ? "private" : "public")}"
                : $"Name: {name.Trim()}, slug: {slug.Trim()}, {(isPrivate ? "private" : "public")}";

            // Compared with the others after normalizing the name, so the environment does not clash with itself.
            var all = await environments.ListAsync(cancellationToken);
            environment.Rename(name);
            if (all.Any(e => e.Id != environment.Id && string.Equals(e.Name, environment.Name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new DomainConflictException($"Environment '{environment.Name}' already exists.");
            }

            if (slug is not null)
            {
                environment.ChangeSlug(slug);
                ClaimSlug(environment, environment.Slug, all);
            }

            if (isPrivate)
            {
                environment.MakePrivate();
            }
            else
            {
                environment.MakePublic();
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);
            return Summarize(admin, environment, await roleAssignments.ListForUserAsync(admin.Id, cancellationToken));
        }, cancellationToken);
    }

    /// <summary>
    /// Forgets the agent's credentials and drops its connection: for a lost or compromised host. The agent cannot
    /// connect again until it is enrolled with a new token; containers on the host keep running.
    /// </summary>
    public Task RevokeAgentAsync(EnvironmentId id, CancellationToken cancellationToken)
    {
        var draft = new AuditDraft(AuditAction.AgentRevoked, new EnvironmentAuditTarget(id, id.ToString()));
        return audit.RunAsync(draft, async () =>
        {
            var (_, environment) = await administration.GetAsync(id, cancellationToken);
            draft.Target = new EnvironmentAuditTarget(environment.Id, environment.Name);

            environment.RevokeAgent();
            await unitOfWork.SaveChangesAsync(cancellationToken);

            // After saving: a reconnect that slips in between is refused, since the secret is already gone.
            agents.Disconnect(environment.Id, "agent credentials revoked");
        }, cancellationToken);
    }

    /// <summary>
    /// Removes an environment without stacks: its stacks must be removed first, since each has containers or files on
    /// the host and a deployment history. The database cascade takes the environment's age keys (files encrypted only
    /// for them can no longer be decrypted by the aggregator), registry logins, roles, notification rules and its place
    /// in git connections. The agent is disconnected and cannot connect again; it keeps running on the host until
    /// someone removes it there.
    /// </summary>
    /// <exception cref="NotFoundException">The environment does not exist.</exception>
    /// <exception cref="DomainConflictException">It still has stacks.</exception>
    public Task RemoveAsync(EnvironmentId id, CancellationToken cancellationToken)
    {
        var draft = new AuditDraft(AuditAction.EnvironmentRemoved, new EnvironmentAuditTarget(id, id.ToString()));
        return audit.RunAsync(draft, async () =>
        {
            await currentActor.GetAdministratorAsync(cancellationToken);
            var environment = await environments.FindAsync(id, cancellationToken) ?? throw new NotFoundException("Environment", id);
            draft.Target = new EnvironmentAuditTarget(environment.Id, environment.Name);

            var stackCount = (await stacks.ListByEnvironmentAsync(environment.Id, cancellationToken)).Count;
            if (stackCount > 0)
            {
                throw new DomainConflictException(
                    $"Environment '{environment.Name}' has {stackCount} stack(s); take them down and remove them first.");
            }

            environments.Remove(environment);
            await unitOfWork.SaveChangesAsync(cancellationToken);

            // After saving, as for a revoked agent: a reconnect that slips in between finds no environment.
            agents.Disconnect(environment.Id, "environment removed");
        }, cancellationToken);
    }

    /// <summary>Environments the current user may see, in name order.</summary>
    public async Task<IReadOnlyList<EnvironmentSummary>> ListVisibleAsync(CancellationToken cancellationToken)
    {
        var user = await currentActor.GetAsync(cancellationToken);
        var assignments = await roleAssignments.ListForUserAsync(user.Id, cancellationToken);
        var all = await environments.ListAsync(cancellationToken);

        return all
            .Where(e => AccessPolicy.CanSee(user, e, assignments))
            .Select(e => Summarize(user, e, assignments))
            .ToList();
    }

    private EnvironmentSummary Summarize(Actor user, DockerEnvironment environment, IReadOnlyList<RoleAssignment> assignments)
    {
        var canAdminister = EnvironmentAdministration.CanAdminister(user, environment, assignments);
        return new(
            environment.Id,
            environment.Name,
            environment.Slug,
            environment.FormerSlugs.ToList(),
            environment.IsPrivate,
            environment.IsEnrolled,
            agents.IsOnline(environment.Id),
            environment.AgentHostname,
            environment.AgentVersion,
            environment.LastSeenAt,
            AccessPolicy.EffectiveRole(user, environment, assignments),
            canAdminister ? environment.EnrollmentTokenExpiresAt : null,
            canAdminister);
    }

    /// <summary>
    /// Checks that no other environment has the slug now, and takes it from one that had it before: its old links then
    /// lead to this environment.
    /// </summary>
    private static void ClaimSlug(DockerEnvironment environment, string slug, IReadOnlyList<DockerEnvironment> all)
    {
        if (all.Any(e => e.Id != environment.Id && e.Slug == slug))
        {
            throw new DomainConflictException($"Another environment already has the slug '{slug}'.");
        }

        foreach (var other in all.Where(e => e.Id != environment.Id && e.FormerSlugs.Contains(slug)))
        {
            other.ForgetFormerSlug(slug);
        }
    }

    private static EnrollmentToken IssueToken(DockerEnvironment environment, DateTimeOffset now)
    {
        var token = environment.IssueEnrollmentToken(now, DockerEnvironment.DefaultEnrollmentTokenLifetime);
        return new EnrollmentToken(token, now + DockerEnvironment.DefaultEnrollmentTokenLifetime);
    }
}
