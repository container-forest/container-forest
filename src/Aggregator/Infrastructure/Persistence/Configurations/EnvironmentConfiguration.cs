using ContainerForest.Aggregator.Domain.Environments;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ContainerForest.Aggregator.Infrastructure.Persistence.Configurations;

internal sealed class EnvironmentConfiguration : IEntityTypeConfiguration<DockerEnvironment>
{
    public const int Sha256HexLength = 64;

    public void Configure(EntityTypeBuilder<DockerEnvironment> builder)
    {
        builder.ToTable("Environments");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();

        builder.Property(e => e.Name).HasMaxLength(DockerEnvironment.MaxNameLength).UseCollation("NOCASE");
        builder.HasIndex(e => e.Name).IsUnique();

        // Null only between the migration that adds it and DatabaseMigrator filling it from the name.
        builder.Property(e => e.Slug).HasMaxLength(DockerEnvironment.MaxSlugLength).IsRequired(false);
        builder.HasIndex(e => e.Slug).IsUnique();
        // A JSON array; former slugs are checked for clashes in code, among the few environments there are.
        builder.PrimitiveCollection(e => e.FormerSlugs).HasField("formerSlugs").UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Property(e => e.EnrollmentTokenHash).HasMaxLength(Sha256HexLength);
        builder.HasIndex(e => e.EnrollmentTokenHash).IsUnique();
        builder.Property(e => e.AgentSecretHash).HasMaxLength(Sha256HexLength);

        builder.Property(e => e.AgentHostname).HasMaxLength(DockerEnvironment.MaxHostnameLength);
        builder.Property(e => e.AgentVersion).HasMaxLength(64);
        builder.Property(e => e.LastBootId).HasMaxLength(64);

        builder.Ignore(e => e.IsEnrolled);
    }
}
