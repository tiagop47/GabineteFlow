using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Communications;

/// <summary>Every table of the module lives in this schema of the single application database.</summary>
internal static class CommunicationsSchema
{
    public const string Name = "communications";

    /// <summary>Key, (ClinicId, Id) alternate key and clinic FK, as for the application's clinic-owned rows.</summary>
    public static void ClinicOwned<T>(EntityTypeBuilder<T> builder)
        where T : ClinicEntity
    {
        builder.HasKey(x => x.Id);
        builder.HasAlternateKey(x => new { x.ClinicId, x.Id });
        builder.HasOne<Clinic>().WithMany().HasForeignKey(x => x.ClinicId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MessageTemplateConfiguration : IEntityTypeConfiguration<MessageTemplate>
{
    public void Configure(EntityTypeBuilder<MessageTemplate> builder)
    {
        CommunicationsSchema.ClinicOwned(builder);
        builder.ToTable(
            "MessageTemplates",
            CommunicationsSchema.Name,
            t => t.HasCheckConstraint("message_template_channel", "\"Channel\" IN ('sms','email')")
        );
        builder.Property(x => x.Name).HasMaxLength(100);
        builder.Property(x => x.Channel).HasMaxLength(10);
        builder.Property(x => x.Subject).HasMaxLength(150);
        builder.Property(x => x.Body).HasMaxLength(5000);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder.HasIndex(x => new { x.ClinicId, x.Name });
        builder
            .HasIndex(x => new { x.ClinicId, x.CreateRequestId })
            .IsUnique()
            .HasDatabaseName(TemplatesService.CreateRequestIndex)
            .HasFilter(""" "CreateRequestId" IS NOT NULL """);
    }
}

internal sealed class CommunicationSettingsConfiguration : IEntityTypeConfiguration<CommunicationSettings>
{
    public void Configure(EntityTypeBuilder<CommunicationSettings> builder)
    {
        CommunicationsSchema.ClinicOwned(builder);
        builder.ToTable(
            "CommunicationSettings",
            CommunicationsSchema.Name,
            t =>
                t.HasCheckConstraint(
                    "communication_reminder_hours",
                    "\"ReminderHoursBefore\" BETWEEN 1 AND 72"
                )
        );
        builder.Ignore(x => x.QuietHours);
        builder.Property(x => x.SmsSender).HasMaxLength(16);
        builder.Property(x => x.BirthdaySmsEnabled).HasDefaultValue(true);
        builder.Property(x => x.BirthdayLastResult).HasMaxLength(1000);
        builder.Property(x => x.Version).IsConcurrencyToken();
        // One row per clinic.
        builder.HasIndex(x => x.ClinicId).IsUnique();
    }
}

internal sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        CommunicationsSchema.ClinicOwned(builder);
        builder.ToTable(
            "outbox_messages",
            CommunicationsSchema.Name,
            t => t.HasCheckConstraint("outbox_purpose", "\"Purpose\" IN ('transactional','promotional')")
        );
        builder.Property(x => x.OrganizationId).IsRequired();
        builder.Property(x => x.Channel).HasMaxLength(10).IsRequired();
        builder.Property(x => x.Recipient).HasMaxLength(256).IsRequired();
        builder.Property(x => x.RecipientName).HasMaxLength(200);
        builder.Property(x => x.Subject).HasMaxLength(300);
        builder.Property(x => x.Content).IsRequired();
        builder.Property(x => x.EventKey).HasMaxLength(200).IsRequired();
        builder.Property(x => x.MessageType).HasMaxLength(50).IsRequired();
        builder.Property(x => x.Status).HasConversion<int>().IsRequired();
        builder.Property(x => x.LastError).HasMaxLength(2000);
        builder.Property(x => x.ExternalMessageId).HasMaxLength(200);
        builder.Property(x => x.Purpose).HasMaxLength(20).HasDefaultValue("transactional");
        builder.HasIndex(x => new { x.Status, x.NextAttemptAt });
        builder
            .HasIndex(x => new
            {
                x.OrganizationId,
                x.Channel,
                x.EventKey,
            })
            .IsUnique();
        // Pending reminders of one appointment are withdrawn when it moves or is cancelled.
        builder.HasIndex(x => new { x.AppointmentId, x.Status }).HasFilter("\"AppointmentId\" IS NOT NULL");
        builder.HasIndex(x => new { x.ClinicId, x.CreatedAt });
        builder.HasIndex(x => x.CreatedAt);
        builder
            .HasOne<ClinicOrganization>()
            .WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.ClinicId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.ClinicId })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CommunicationPreferencesConfiguration
    : IEntityTypeConfiguration<CommunicationPreferences>
{
    public void Configure(EntityTypeBuilder<CommunicationPreferences> builder)
    {
        builder.ToTable("recipient_preferences", CommunicationsSchema.Name);
        builder.HasKey(x => new { x.OrganizationId, x.PatientId });
        builder.Property(x => x.UpdatedBy).HasMaxLength(450);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder
            .HasOne<Patient>()
            .WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.PatientId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}

// Platform ledgers: written with raw SQL on their own connections (autocommit, row locks, exclusion constraints).
// Mapped only so the application migrations own the tables.

internal sealed class SmsWalletConfiguration : IEntityTypeConfiguration<SmsWallet>
{
    public void Configure(EntityTypeBuilder<SmsWallet> builder)
    {
        builder.ToTable("sms_wallets", CommunicationsSchema.Name);
        builder.HasKey(x => x.OrganizationId);
    }
}

internal sealed class SmsLedgerEntryConfiguration : IEntityTypeConfiguration<SmsLedgerEntry>
{
    public void Configure(EntityTypeBuilder<SmsLedgerEntry> builder)
    {
        builder.ToTable(
            "sms_ledger",
            CommunicationsSchema.Name,
            t => t.HasCheckConstraint("sms_ledger_amount", "\"Amount\" <> 0 OR \"Kind\" = 'Settle'")
        );
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(10);
        builder.Property(x => x.Reason).HasMaxLength(200).IsRequired();
        builder.Property(x => x.ActorId).HasMaxLength(450).IsRequired();
        builder.HasIndex(x => new { x.OrganizationId, x.At });
        builder
            .HasIndex(x => new { x.OrganizationId, x.RequestId })
            .IsUnique()
            .HasFilter(""" "RequestId" IS NOT NULL """);
        builder.HasIndex(x => new { x.MessageId, x.Kind }).IsUnique().HasFilter("\"MessageId\" IS NOT NULL");
    }
}

internal sealed class SendQuotaConfiguration : IEntityTypeConfiguration<SendQuota>
{
    public void Configure(EntityTypeBuilder<SendQuota> builder)
    {
        builder.ToTable(
            "send_quotas",
            CommunicationsSchema.Name,
            t => t.HasCheckConstraint("send_quota_used", "\"Used\" >= 0")
        );
        builder.HasKey(x => new
        {
            x.Scope,
            x.Channel,
            x.Day,
        });
        builder.Property(x => x.Channel).HasMaxLength(5);
    }
}

internal sealed class SendQuotaUsageConfiguration : IEntityTypeConfiguration<SendQuotaUsage>
{
    public void Configure(EntityTypeBuilder<SendQuotaUsage> builder)
    {
        builder.ToTable("send_quota_usage", CommunicationsSchema.Name);
        builder.HasKey(x => x.MessageId);
        builder.HasIndex(x => x.Day);
    }
}

internal sealed class SmsBalanceReadingConfiguration : IEntityTypeConfiguration<SmsBalanceReading>
{
    public void Configure(EntityTypeBuilder<SmsBalanceReading> builder)
    {
        builder.ToTable("sms_balance_readings", CommunicationsSchema.Name);
        builder.HasKey(x => x.OrganizationId);
        builder.Property(x => x.OrganizationId).ValueGeneratedNever();
        builder.Property(x => x.AccountRevision).HasMaxLength(64);
        builder.Property(x => x.LastError).HasMaxLength(200);
    }
}

internal sealed class ProviderHealthConfiguration : IEntityTypeConfiguration<ProviderHealth>
{
    public void Configure(EntityTypeBuilder<ProviderHealth> builder)
    {
        builder.ToTable("provider_health", CommunicationsSchema.Name);
        builder.HasKey(x => x.Channel);
        builder.Property(x => x.Channel).HasMaxLength(5);
    }
}

internal sealed class CommunicationReservationConfiguration
    : IEntityTypeConfiguration<CommunicationReservation>
{
    public void Configure(EntityTypeBuilder<CommunicationReservation> builder)
    {
        // The cooldown exclusion constraints (btree_gist) are created by the migration in SQL.
        builder.ToTable("communication_reservations", CommunicationsSchema.Name);
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Channel).HasMaxLength(5).IsRequired();
        builder.Property(x => x.RecipientKey).HasMaxLength(64).IsRequired();
        builder.Property(x => x.ClientKey).HasMaxLength(64);
        builder.Property(x => x.EventKey).HasMaxLength(64).IsRequired();
        builder
            .HasIndex(x => new
            {
                x.OrganizationId,
                x.Channel,
                x.RecipientKey,
                x.EventKey,
            })
            .IsUnique();
        builder
            .HasIndex(x => new
            {
                x.OrganizationId,
                x.Channel,
                x.ClientKey,
                x.EventKey,
            })
            .IsUnique();
    }
}
