using GabineteFlow.Admin.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Admin.Core.Configuration;

// Snake-case columns: the backup agent (deploy/vps/backup) reads and writes these tables with psql.
public sealed class BackupPolicyConfiguration : IEntityTypeConfiguration<BackupPolicy>
{
    public void Configure(EntityTypeBuilder<BackupPolicy> builder)
    {
        builder.ToTable(
            "backup_policy",
            "admin",
            t =>
            {
                t.HasCheckConstraint("backup_policy_singleton", $"id = '{BackupPolicy.SingletonId}'");
                t.HasCheckConstraint(
                    "backup_policy_retention",
                    "local_retention_days BETWEEN 1 AND 365 AND remote_retention_days BETWEEN 1 AND 3650 AND restore_test_interval_days BETWEEN 0 AND 90"
                );
            }
        );
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.Enabled).HasColumnName("enabled");
        builder.Property(x => x.DailyAt).HasColumnName("daily_at");
        builder.Property(x => x.TimeZone).HasColumnName("time_zone").HasMaxLength(80);
        builder.Property(x => x.LocalRetentionDays).HasColumnName("local_retention_days");
        builder.Property(x => x.RemoteRetentionDays).HasColumnName("remote_retention_days");
        builder.Property(x => x.RestoreTestIntervalDays).HasColumnName("restore_test_interval_days");
        builder
            .Property(x => x.EncryptionRecipients)
            .HasColumnName("encryption_recipients")
            .HasMaxLength(1000);
        builder.Property(x => x.AgentPublicKey).HasColumnName("agent_public_key").HasMaxLength(1000);
        builder.Property(x => x.AgentSeenAt).HasColumnName("agent_seen_at");
        builder.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasMaxLength(256);
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        builder.Property(x => x.Version).HasColumnName("version").IsConcurrencyToken();
        builder.Ignore(x => x.Recipients);
    }
}

public sealed class BackupDestinationConfiguration : IEntityTypeConfiguration<BackupDestination>
{
    public void Configure(EntityTypeBuilder<BackupDestination> builder)
    {
        builder.ToTable(
            "backup_destinations",
            "admin",
            t => t.HasCheckConstraint("backup_destination_port", "port BETWEEN 1 AND 65535")
        );
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.Name).HasColumnName("name").HasMaxLength(100);
        builder.Property(x => x.Host).HasColumnName("host").HasMaxLength(253);
        builder.Property(x => x.Port).HasColumnName("port");
        builder.Property(x => x.Username).HasColumnName("username").HasMaxLength(32);
        builder.Property(x => x.RemoteDirectory).HasColumnName("remote_directory").HasMaxLength(251);
        builder.Property(x => x.HostKey).HasColumnName("host_key").HasMaxLength(2100);
        builder.Property(x => x.ObservedHostKey).HasColumnName("observed_host_key").HasMaxLength(2100);
        builder.Property(x => x.Active).HasColumnName("active");
        builder.Property(x => x.TestRequestedAt).HasColumnName("test_requested_at");
        builder.Property(x => x.LastTestAt).HasColumnName("last_test_at");
        builder.Property(x => x.LastTestSucceeded).HasColumnName("last_test_succeeded");
        builder.Property(x => x.LastTestMessage).HasColumnName("last_test_message").HasMaxLength(1000);
        builder.Property(x => x.LastUploadAt).HasColumnName("last_upload_at");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.Version).HasColumnName("version").IsConcurrencyToken();
    }
}

public sealed class BackupRunConfiguration : IEntityTypeConfiguration<BackupRun>
{
    public void Configure(EntityTypeBuilder<BackupRun> builder)
    {
        builder.ToTable("backup_runs", "admin");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.Trigger).HasColumnName("trigger").HasMaxLength(20);
        builder.Property(x => x.RequestedBy).HasColumnName("requested_by").HasMaxLength(256);
        builder.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.RequestedAt).HasColumnName("requested_at");
        builder.Property(x => x.StartedAt).HasColumnName("started_at");
        builder.Property(x => x.FinishedAt).HasColumnName("finished_at");
        builder.Property(x => x.ArchiveName).HasColumnName("archive_name").HasMaxLength(200);
        builder.Property(x => x.SizeBytes).HasColumnName("size_bytes");
        builder.Property(x => x.Sha256).HasColumnName("sha256").HasMaxLength(64);
        builder.Property(x => x.Encrypted).HasColumnName("encrypted");
        builder.Property(x => x.RestoreVerified).HasColumnName("restore_verified");
        builder.Property(x => x.DestinationResults).HasColumnName("destination_results").HasMaxLength(4000);
        builder.Property(x => x.Message).HasColumnName("message").HasMaxLength(2000);
        builder.HasIndex(x => x.RequestedAt);
        // At most one pending or running execution: the agent claims requests one at a time.
        builder
            .HasIndex(x => x.Status)
            .IsUnique()
            .HasFilter("status IN ('Requested', 'Running')")
            .HasDatabaseName("ix_backup_runs_single_active");
    }
}
