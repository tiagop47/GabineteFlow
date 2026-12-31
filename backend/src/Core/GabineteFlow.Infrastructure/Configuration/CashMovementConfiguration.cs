using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class CashMovementConfiguration : IEntityTypeConfiguration<CashMovement>
{
    public void Configure(EntityTypeBuilder<CashMovement> builder)
    {
        ClinicEntityConfiguration.Configure(builder);
        OrganizationPatientConfiguration.Configure(builder);
        builder.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        builder
            .Property(x => x.FiscalChannel)
            .HasConversion<string>()
            .HasMaxLength(20)
            .HasDefaultValue(FiscalChannel.SemDocumento);
        builder.Property(x => x.Method).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Amount).HasPrecision(8, 2);
        builder.Property(x => x.Description).HasMaxLength(250);
        builder.Property(x => x.CreatedBy).HasMaxLength(100);
        builder.Property(x => x.IdempotencyKey).HasMaxLength(CashMovement.MaxIdempotencyKeyLength);
        builder.HasIndex(x => new { x.ClinicId, x.CreatedAt });
        builder.HasIndex(x => new { x.ClinicId, x.CashDate });
        builder
            .HasIndex(x => new { x.ClinicId, x.IdempotencyKey })
            .IsUnique()
            .HasFilter("\"IdempotencyKey\" IS NOT NULL")
            .HasDatabaseName("IX_CashMovements_ClinicId_IdempotencyKey");
        builder
            .HasOne<Sale>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.SaleId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder
            .HasOne<GiftVoucher>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.GiftVoucherId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ClinicId, x.GiftVoucherId });
        builder.ToTable(t =>
        {
            t.HasCheckConstraint(
                "cash_movement_type",
                "\"Type\" IN ('Income','Expense','Float','Withdrawal')"
            );
            t.HasCheckConstraint(
                "cash_movement_fiscal_channel",
                "\"FiscalChannel\" IN ('Moloni','Xd','Externo','SemDocumento')"
            );
            t.HasCheckConstraint(
                "cash_movement_method",
                "\"Method\" IN ('Cash','Card','MbWay','BankTransfer','Other')"
            );
        });
    }
}
