namespace ContainerForest.Aggregator.Domain.Common;

/// <summary>
/// Id wrapper over <see cref="Guid"/> that keeps ids of different entities from being mixed up.
/// Generic code (EF Core converters, route binding) creates ids through <see cref="From"/>.
/// </summary>
public interface IStronglyTypedId<TSelf> : IEquatable<TSelf>
    where TSelf : struct, IStronglyTypedId<TSelf>
{
    Guid Value { get; }

    static abstract TSelf From(Guid value);
}

public readonly record struct EnvironmentId(Guid Value) : IStronglyTypedId<EnvironmentId>
{
    public static EnvironmentId New() => new(Guid.CreateVersion7());
    public static EnvironmentId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct RepositoryId(Guid Value) : IStronglyTypedId<RepositoryId>
{
    public static RepositoryId New() => new(Guid.CreateVersion7());
    public static RepositoryId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct GitConnectionId(Guid Value) : IStronglyTypedId<GitConnectionId>
{
    public static GitConnectionId New() => new(Guid.CreateVersion7());
    public static GitConnectionId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct StackId(Guid Value) : IStronglyTypedId<StackId>
{
    public static StackId New() => new(Guid.CreateVersion7());
    public static StackId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct DeploymentId(Guid Value) : IStronglyTypedId<DeploymentId>
{
    public static DeploymentId New() => new(Guid.CreateVersion7());
    public static DeploymentId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct UserId(Guid Value) : IStronglyTypedId<UserId>
{
    public static UserId New() => new(Guid.CreateVersion7());
    public static UserId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct RoleAssignmentId(Guid Value) : IStronglyTypedId<RoleAssignmentId>
{
    public static RoleAssignmentId New() => new(Guid.CreateVersion7());
    public static RoleAssignmentId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct NotificationChannelId(Guid Value) : IStronglyTypedId<NotificationChannelId>
{
    public static NotificationChannelId New() => new(Guid.CreateVersion7());
    public static NotificationChannelId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct NotificationRuleId(Guid Value) : IStronglyTypedId<NotificationRuleId>
{
    public static NotificationRuleId New() => new(Guid.CreateVersion7());
    public static NotificationRuleId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct NotificationId(Guid Value) : IStronglyTypedId<NotificationId>
{
    public static NotificationId New() => new(Guid.CreateVersion7());
    public static NotificationId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct RegistryCredentialId(Guid Value) : IStronglyTypedId<RegistryCredentialId>
{
    public static RegistryCredentialId New() => new(Guid.CreateVersion7());
    public static RegistryCredentialId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct AgeKeyId(Guid Value) : IStronglyTypedId<AgeKeyId>
{
    public static AgeKeyId New() => new(Guid.CreateVersion7());
    public static AgeKeyId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct ApiTokenId(Guid Value) : IStronglyTypedId<ApiTokenId>
{
    public static ApiTokenId New() => new(Guid.CreateVersion7());
    public static ApiTokenId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct CliAuthorizationId(Guid Value) : IStronglyTypedId<CliAuthorizationId>
{
    public static CliAuthorizationId New() => new(Guid.CreateVersion7());
    public static CliAuthorizationId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct AuditEntryId(Guid Value) : IStronglyTypedId<AuditEntryId>
{
    public static AuditEntryId New() => new(Guid.CreateVersion7());
    public static AuditEntryId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct SigningKeyId(Guid Value) : IStronglyTypedId<SigningKeyId>
{
    public static SigningKeyId New() => new(Guid.CreateVersion7());
    public static SigningKeyId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct StoredSettingId(Guid Value) : IStronglyTypedId<StoredSettingId>
{
    public static StoredSettingId New() => new(Guid.CreateVersion7());
    public static StoredSettingId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct BackupRunId(Guid Value) : IStronglyTypedId<BackupRunId>
{
    public static BackupRunId New() => new(Guid.CreateVersion7());
    public static BackupRunId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct ImagePolicyId(Guid Value) : IStronglyTypedId<ImagePolicyId>
{
    public static ImagePolicyId New() => new(Guid.CreateVersion7());
    public static ImagePolicyId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct ImageUpdateRecordId(Guid Value) : IStronglyTypedId<ImageUpdateRecordId>
{
    public static ImageUpdateRecordId New() => new(Guid.CreateVersion7());
    public static ImageUpdateRecordId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct SecretEditRecordId(Guid Value) : IStronglyTypedId<SecretEditRecordId>
{
    public static SecretEditRecordId New() => new(Guid.CreateVersion7());
    public static SecretEditRecordId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct RecoveryKeyId(Guid Value) : IStronglyTypedId<RecoveryKeyId>
{
    public static RecoveryKeyId New() => new(Guid.CreateVersion7());
    public static RecoveryKeyId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct ReencryptionRecordId(Guid Value) : IStronglyTypedId<ReencryptionRecordId>
{
    public static ReencryptionRecordId New() => new(Guid.CreateVersion7());
    public static ReencryptionRecordId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct AggregatorSigningKeyId(Guid Value) : IStronglyTypedId<AggregatorSigningKeyId>
{
    public static AggregatorSigningKeyId New() => new(Guid.CreateVersion7());
    public static AggregatorSigningKeyId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct UpdateRunId(Guid Value) : IStronglyTypedId<UpdateRunId>
{
    public static UpdateRunId New() => new(Guid.CreateVersion7());
    public static UpdateRunId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}

public readonly record struct FileEditRecordId(Guid Value) : IStronglyTypedId<FileEditRecordId>
{
    public static FileEditRecordId New() => new(Guid.CreateVersion7());
    public static FileEditRecordId From(Guid value) => new(value);
    public override string ToString() => Value.ToString();
}
