using ContainerForest.Aggregator.Domain.Access;
using ContainerForest.Aggregator.Domain.Environments;
using ContainerForest.Aggregator.Domain.SystemUpdates;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ContainerForest.Aggregator.Infrastructure.Persistence.Configurations;

internal sealed class UpdateRunConfiguration : IEntityTypeConfiguration<UpdateRun>
{
    public void Configure(EntityTypeBuilder<UpdateRun> builder)
    {
        builder.ToTable("UpdateRuns");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.StartedByName).HasMaxLength(User.MaxUserNameLength);
        builder.Property(r => r.Channel).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.TargetTag).HasMaxLength(UpdateRun.MaxTagLength);
        builder.Property(r => r.TargetLabel).HasMaxLength(UpdateRun.MaxLabelLength);
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.Step).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.StepState).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.StepMessage).HasMaxLength(UpdateRunItem.MaxMessageLength);
        builder.Property(r => r.BackupPath).HasMaxLength(UpdateRun.MaxPathLength);
        builder.Property(r => r.BackupHostPath).HasMaxLength(UpdateRun.MaxPathLength);
        builder.Property(r => r.BackupObjectKey).HasMaxLength(UpdateRun.MaxPathLength);
        builder.HasIndex(r => r.Status);
        builder.HasIndex(r => r.CreatedAt);

        // The record outlives the user who started it, as the audit log does.
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.StartedBy).OnDelete(DeleteBehavior.SetNull);

        builder.OwnsMany<UpdateRunItem>("items", items =>
        {
            items.ToTable("UpdateRunItems");
            items.WithOwner().HasForeignKey("UpdateRunId");
            items.HasKey("UpdateRunId", nameof(UpdateRunItem.Sequence));
            items.Property(i => i.Sequence).ValueGeneratedNever();
            items.Property(i => i.Component).HasConversion<string>().HasMaxLength(16);
            items.Property(i => i.EnvironmentName).HasMaxLength(DockerEnvironment.MaxNameLength);
            items.Property(i => i.ContainerId).HasMaxLength(128);
            items.Property(i => i.ContainerName).HasMaxLength(256);
            items.Property(i => i.Project).HasMaxLength(128);
            items.Property(i => i.Service).HasMaxLength(128);
            items.Property(i => i.Image).HasMaxLength(UpdateRun.MaxPathLength);
            items.Property(i => i.FromLabel).HasMaxLength(UpdateRun.MaxLabelLength);
            items.Property(i => i.State).HasConversion<string>().HasMaxLength(16);
            items.Property(i => i.Message).HasMaxLength(UpdateRunItem.MaxMessageLength);
            items.Property(i => i.AgentUpdateId).HasMaxLength(36);
            items.Property(i => i.Log).HasMaxLength(UpdateRunItem.MaxLogLength);

            // A removed environment keeps its rows: they say what happened on it.
            items.Ignore(i => i.IsInProgress);
        });
        builder.Navigation("items").UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Ignore(r => r.Items);
        builder.Ignore(r => r.IsActive);
    }
}
