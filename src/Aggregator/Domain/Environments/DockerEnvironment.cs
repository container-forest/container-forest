using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.RegularExpressions;
using ContainerForest.Aggregator.Domain.Common;

namespace ContainerForest.Aggregator.Domain.Environments;

/// <summary>
/// A Docker host managed by one agent. The environment id doubles as the agent id,
/// so the environment of a connection always follows from the agent's credentials.
/// </summary>
/// <remarks>Named DockerEnvironment to avoid clashing with <see cref="System.Environment"/>.</remarks>
public sealed partial class DockerEnvironment : Entity<EnvironmentId>
{
    public const int MaxNameLength = 64;

    /// <summary>The longest slug; the panel's URLs carry it (<c>/env/&lt;slug&gt;/…</c>).</summary>
    public const int MaxSlugLength = 63;

    /// <summary>How many earlier slugs an environment keeps for redirecting old links.</summary>
    public const int MaxFormerSlugs = 20;

    private readonly List<string> formerSlugs = [];

    public const int MaxHostnameLength = 253;

    public static readonly TimeSpan DefaultEnrollmentTokenLifetime = TimeSpan.FromHours(24);

    private DockerEnvironment(EnvironmentId id, string name, string slug, bool isPrivate, DateTimeOffset createdAt)
        : base(id)
    {
        Name = name;
        Slug = slug;
        IsPrivate = isPrivate;
        CreatedAt = createdAt;
    }

    // For EF Core.
    private DockerEnvironment()
    {
        Name = null!;
        Slug = null!;
    }

    public string Name { get; private set; }

    /// <summary>
    /// The environment's name in the panel's URLs: lowercase letters, digits and hyphens. Made from the name when the
    /// environment is created and changed only on purpose, so renaming an environment keeps its links.
    /// </summary>
    public string Slug { get; private set; }

    /// <summary>Slugs the environment had before, newest last: old links to them still lead here.</summary>
    public IReadOnlyList<string> FormerSlugs => formerSlugs;

    /// <summary>A private environment is visible only to users with a role on it or on one of its stacks.</summary>
    public bool IsPrivate { get; private set; }

    public DateTimeOffset CreatedAt { get; private init; }

    public string? EnrollmentTokenHash { get; private set; }

    public DateTimeOffset? EnrollmentTokenExpiresAt { get; private set; }

    public string? AgentSecretHash { get; private set; }

    public DateTimeOffset? EnrolledAt { get; private set; }

    /// <summary>Hostname the agent reported when it enrolled.</summary>
    public string? AgentHostname { get; private set; }

    public string? AgentVersion { get; private set; }

    /// <summary>Host boot id reported in the last Hello; a new value means the host rebooted.</summary>
    public string? LastBootId { get; private set; }

    public DateTimeOffset? LastSeenAt { get; private set; }

    public bool IsEnrolled => AgentSecretHash is not null;

    /// <param name="slug">Null makes one from the name; the caller checks that it is unique.</param>
    public static DockerEnvironment Create(string name, bool isPrivate, DateTimeOffset now, string? slug = null)
    {
        var normalized = NormalizeName(name);
        return new(EnvironmentId.New(), normalized, slug is null ? SlugFrom(normalized) : NormalizeSlug(slug), isPrivate, now);
    }

    public void Rename(string name) => Name = NormalizeName(name);

    /// <summary>
    /// Gives the environment a new slug; the old one is kept in <see cref="FormerSlugs"/> so links to it still work.
    /// The caller checks that no other environment has the new slug.
    /// </summary>
    public void ChangeSlug(string slug)
    {
        var normalized = NormalizeSlug(slug);
        if (normalized == Slug)
        {
            return;
        }

        formerSlugs.Remove(normalized);
        formerSlugs.Remove(Slug);
        formerSlugs.Add(Slug);
        if (formerSlugs.Count > MaxFormerSlugs)
        {
            formerSlugs.RemoveAt(0);
        }

        Slug = normalized;
    }

    /// <summary>Lets another environment take a slug this one used to have; its old links then lead there.</summary>
    public void ForgetFormerSlug(string slug) => formerSlugs.Remove(slug);

    public static bool IsValidSlug(string slug) => slug.Length <= MaxSlugLength && SlugPattern().IsMatch(slug);

    /// <summary>
    /// A slug made from a name: lowercase ASCII letters and digits, with a hyphen for every run of anything else
    /// ("Prod EU" → "prod-eu"). A name with no such characters gives "env".
    /// </summary>
    public static string SlugFrom(string name)
    {
        var builder = new StringBuilder();
        foreach (var c in name.Normalize(NormalizationForm.FormD).ToLowerInvariant())
        {
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                builder.Append(c);
            }
            else if (char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                // A diacritic of the letter before it ("é" → "e").
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        var slug = builder.ToString().TrimEnd('-');
        if (slug.Length > MaxSlugLength)
        {
            slug = slug[..MaxSlugLength].TrimEnd('-');
        }

        return slug.Length == 0 ? "env" : slug;
    }

    /// <summary>The slug, or the slug with "-2", "-3", … when <paramref name="taken"/> already has it.</summary>
    public static string UniqueSlug(string slug, Func<string, bool> taken)
    {
        if (!taken(slug))
        {
            return slug;
        }

        for (var n = 2; ; n++)
        {
            var suffix = $"-{n}";
            var candidate = (slug.Length + suffix.Length > MaxSlugLength ? slug[..(MaxSlugLength - suffix.Length)] : slug) + suffix;
            if (!taken(candidate))
            {
                return candidate;
            }
        }
    }

    public void MakePrivate() => IsPrivate = true;

    public void MakePublic() => IsPrivate = false;

    /// <summary>
    /// Issues a one-time enrollment token and returns it in plain text; only its hash is kept.
    /// A previously issued, unused token stops working.
    /// </summary>
    public string IssueEnrollmentToken(DateTimeOffset now, TimeSpan lifetime)
    {
        if (lifetime <= TimeSpan.Zero)
        {
            throw new DomainValidationException("Enrollment token lifetime must be positive.");
        }

        var token = SecretToken.Generate();
        EnrollmentTokenHash = SecretToken.Hash(token);
        EnrollmentTokenExpiresAt = now + lifetime;
        return token;
    }

    /// <summary>
    /// Consumes a valid enrollment token and returns a new agent secret in plain text.
    /// Enrolling again replaces the previous secret, so an old agent can no longer connect.
    /// </summary>
    public bool TryEnroll(
        string enrollmentToken, string hostname, DateTimeOffset now, [NotNullWhen(true)] out string? agentSecret)
    {
        agentSecret = null;

        if (EnrollmentTokenHash is null || EnrollmentTokenExpiresAt is not { } expiresAt || now >= expiresAt)
        {
            return false;
        }

        if (!SecretToken.Matches(enrollmentToken, EnrollmentTokenHash))
        {
            return false;
        }

        EnrollmentTokenHash = null;
        EnrollmentTokenExpiresAt = null;
        AgentHostname = NormalizeHostname(hostname);

        agentSecret = SecretToken.Generate();
        AgentSecretHash = SecretToken.Hash(agentSecret);
        EnrolledAt = now;
        AgentVersion = null;
        LastBootId = null;
        return true;
    }

    public bool VerifyAgentSecret(string agentSecret) =>
        AgentSecretHash is not null && SecretToken.Matches(agentSecret, AgentSecretHash);

    /// <summary>
    /// Records an agent connection (its Hello message).
    /// Returns true when the host rebooted since the previous connection, so file secrets must be re-sent.
    /// </summary>
    public bool RecordConnection(string bootId, string agentVersion, DateTimeOffset now)
    {
        if (!IsEnrolled)
        {
            throw new DomainConflictException($"Environment '{Name}' has no enrolled agent.");
        }

        if (string.IsNullOrWhiteSpace(bootId))
        {
            throw new DomainValidationException("Agent reported an empty boot id.");
        }

        var rebooted = LastBootId is not null && LastBootId != bootId;
        LastBootId = bootId;
        AgentVersion = agentVersion;
        TouchLastSeen(now);
        return rebooted;
    }

    public void RecordHeartbeat(DateTimeOffset now) => TouchLastSeen(now);

    /// <summary>Revokes the agent's credentials; the agent must be enrolled again with a new token.</summary>
    public void RevokeAgent()
    {
        AgentSecretHash = null;
        EnrolledAt = null;
        AgentHostname = null;
        AgentVersion = null;
        LastBootId = null;
    }

    private void TouchLastSeen(DateTimeOffset now)
    {
        // Messages can be processed out of order; never move the timestamp back.
        if (LastSeenAt is null || now > LastSeenAt)
        {
            LastSeenAt = now;
        }
    }

    // The hostname is informational: it is shown in the UI and never used for decisions.
    private static string? NormalizeHostname(string hostname)
    {
        var trimmed = hostname.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        return new string(trimmed.Where(c => !char.IsControl(c)).Take(MaxHostnameLength).ToArray());
    }

    private static string NormalizeName(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length is 0 or > MaxNameLength || trimmed.Any(char.IsControl))
        {
            throw new DomainValidationException(
                $"Environment name must be 1-{MaxNameLength} characters without control characters.");
        }

        return trimmed;
    }

    private static string NormalizeSlug(string slug)
    {
        var trimmed = slug.Trim();
        if (!IsValidSlug(trimmed))
        {
            throw new DomainValidationException(
                $"Environment slug must be 1-{MaxSlugLength} lowercase letters, digits and hyphens, starting with a letter or digit.");
        }

        return trimmed;
    }

    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]*\z")]
    private static partial Regex SlugPattern();
}
