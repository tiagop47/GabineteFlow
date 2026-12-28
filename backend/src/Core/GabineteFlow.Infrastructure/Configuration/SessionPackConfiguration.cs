using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class SessionPackTemplateConfiguration : IEntityTypeConfiguration<SessionPackTemplate>
{
    public void Configure(EntityTypeBuilder<SessionPackTemplate> builder)
    {
        OrganizationOwnedConfiguration.Configure(builder);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder.Property(x => x.Active).HasDefaultValue(true);
        builder
            .HasOne<Article>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.ArticleId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder
            .HasOne<Service>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.ServiceId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ClinicId, x.ArticleId }).IsUnique();
        builder.ToTable(t =>
        {
            t.HasCheckConstraint(
                "session_pack_template_sessions",
                $"\"SessionCount\" BETWEEN {SessionPackTemplate.MinSessionCount} AND {SessionPackTemplate.MaxSessionCount}"
            );
            t.HasCheckConstraint(
                "session_pack_template_validity",
                $"\"ValidityDays\" IS NULL OR \"ValidityDays\" BETWEEN 1 AND {SessionPackTemplate.MaxValidityDays}"
            );
        });
    }
}

public sealed class PatientSessionPackConfiguration : IEntityTypeConfiguration<PatientSessionPack>
{
    public void Configure(EntityTypeBuilder<PatientSessionPack> builder)
    {
        ClinicEntityConfiguration.Configure(builder);
        OrganizationPatientConfiguration.Configure(builder);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder.Property(x => x.Name).HasMaxLength(PatientSessionPack.MaxNameLength);
        builder
            .HasOne<SessionPackTemplate>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.TemplateId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder
            .HasOne<Sale>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.SaleId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ClinicId, x.SaleLineId }).IsUnique();
        builder.HasIndex(x => new { x.ClinicId, x.PatientId });
        builder.HasIndex(x => new { x.ClinicId, x.SaleId });
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("patient_session_pack_granted", "\"GrantedSessions\" >= 1");
            t.HasCheckConstraint("patient_session_pack_remaining", "\"RemainingSessions\" >= 0");
            t.HasCheckConstraint("patient_session_pack_consumed", "\"ConsumedSessions\" >= 0");
        });
    }
}

public sealed class SessionPackLedgerEntryConfiguration : IEntityTypeConfiguration<SessionPackLedgerEntry>
{
    public void Configure(EntityTypeBuilder<SessionPackLedgerEntry> builder)
    {
        ClinicEntityConfiguration.Configure(builder);
        OrganizationPatientConfiguration.Configure(builder);
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.IdempotencyKey).HasMaxLength(SessionPackLedgerEntry.MaxIdempotencyKeyLength);
        builder.Property(x => x.Reason).HasMaxLength(SessionPackLedgerEntry.MaxReasonLength);
        builder.Property(x => x.ActorId).HasMaxLength(450);
        builder
            .HasOne<PatientSessionPack>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.PackId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ClinicId, x.PackId });
        // One consume per appointment, ever; one idempotency key per clinic, ever.
        builder
            .HasIndex(
                x => new { x.ClinicId, x.AppointmentId },
                "IX_SessionPackLedgerEntries_ConsumeAppointment"
            )
            .IsUnique()
            .HasFilter("\"Kind\" = 'Consume' AND \"AppointmentId\" IS NOT NULL");
        builder
            .HasIndex(
                x => new { x.ClinicId, x.AppointmentId },
                "IX_SessionPackLedgerEntries_RestoreAppointment"
            )
            .IsUnique()
            .HasFilter("\"Kind\" = 'Restore' AND \"AppointmentId\" IS NOT NULL");
        builder
            .HasIndex(x => new { x.ClinicId, x.IdempotencyKey })
            .IsUnique()
            .HasFilter("\"IdempotencyKey\" IS NOT NULL")
            .HasDatabaseName("IX_SessionPackLedgerEntries_IdempotencyKey");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint(
                "session_pack_ledger_kind",
                "\"Kind\" IN ('Purchase','Consume','Void','Adjust','Restore')"
            );
            t.HasCheckConstraint("session_pack_ledger_delta", "\"Delta\" <> 0");
            t.HasCheckConstraint("session_pack_ledger_balance", "\"BalanceAfter\" >= 0");
            t.HasCheckConstraint(
                "session_pack_ledger_settlement_snapshot",
                "(\"SettlementExplicitPack\" IS NULL AND \"GrantedAfter\" IS NULL AND \"ConsumedAfter\" IS NULL) OR (\"SettlementExplicitPack\" IS NOT NULL AND \"GrantedAfter\" >= 1 AND \"ConsumedAfter\" >= 0)"
            );
        });
    }
}
