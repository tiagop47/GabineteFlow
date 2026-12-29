using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class GiftVoucherConfiguration : IEntityTypeConfiguration<GiftVoucher>
{
    public void Configure(EntityTypeBuilder<GiftVoucher> builder)
    {
        ClinicEntityConfiguration.Configure(builder);
        OrganizationPatientConfiguration.Configure(builder);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder.Property(x => x.Code).HasMaxLength(GiftVoucher.MaxCodeLength);
        builder.Property(x => x.InitialAmount).HasPrecision(10, 2);
        builder.Property(x => x.RemainingAmount).HasPrecision(10, 2);
        builder.Property(x => x.PaymentMethod).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.RecipientName).HasMaxLength(GiftVoucher.MaxNameLength);
        builder.Property(x => x.BuyerName).HasMaxLength(GiftVoucher.MaxNameLength);
        builder.Property(x => x.Notes).HasMaxLength(GiftVoucher.MaxNotesLength);
        builder.Property(x => x.IssuedBy).HasMaxLength(450);
        builder.Property(x => x.VoidedBy).HasMaxLength(450);
        builder.Property(x => x.VoidReason).HasMaxLength(GiftVoucher.MaxVoidReasonLength);
        builder.Property(x => x.IdempotencyKey).HasMaxLength(GiftVoucher.MaxIdempotencyKeyLength);
        builder.HasIndex(x => new { x.ClinicId, x.Code }).IsUnique();
        builder.HasIndex(x => new { x.ClinicId, x.IdempotencyKey }).IsUnique();
        builder.HasIndex(x => new { x.ClinicId, x.PatientId });
        builder.ToTable(t =>
        {
            t.HasCheckConstraint(
                "gift_voucher_amount",
                FormattableString.Invariant(
                    $"\"InitialAmount\" > 0 AND \"InitialAmount\" <= {GiftVoucher.MaxAmount}"
                )
            );
            t.HasCheckConstraint("gift_voucher_remaining", "\"RemainingAmount\" >= 0");
            t.HasCheckConstraint(
                "gift_voucher_remaining_within_initial",
                "\"RemainingAmount\" <= \"InitialAmount\""
            );
            t.HasCheckConstraint(
                "gift_voucher_payment_method",
                "\"PaymentMethod\" IN ('Cash','Card','MbWay','BankTransfer','Other')"
            );
        });
    }
}

public sealed class GiftVoucherLedgerEntryConfiguration : IEntityTypeConfiguration<GiftVoucherLedgerEntry>
{
    public void Configure(EntityTypeBuilder<GiftVoucherLedgerEntry> builder)
    {
        OrganizationOwnedConfiguration.Configure(builder);
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Delta).HasPrecision(10, 2);
        builder.Property(x => x.BalanceAfter).HasPrecision(10, 2);
        builder.Property(x => x.IdempotencyKey).HasMaxLength(GiftVoucherLedgerEntry.MaxIdempotencyKeyLength);
        builder.Property(x => x.Reference).HasMaxLength(GiftVoucherLedgerEntry.MaxReferenceLength);
        builder.Property(x => x.ActorId).HasMaxLength(450);
        builder
            .HasOne<GiftVoucher>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.VoucherId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ClinicId, x.VoucherId });
        builder
            .HasIndex(x => new { x.ClinicId, x.VoucherId }, "IX_GiftVoucherLedgerEntries_VoidVoucher")
            .IsUnique()
            .HasFilter("\"Kind\" = 'Void'");
        // One idempotency key per clinic, ever: it replays the stored movement or conflicts.
        builder
            .HasIndex(x => new { x.ClinicId, x.IdempotencyKey })
            .IsUnique()
            .HasFilter("\"IdempotencyKey\" IS NOT NULL");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("gift_voucher_ledger_kind", "\"Kind\" IN ('Issue','Redeem','Void')");
            t.HasCheckConstraint("gift_voucher_ledger_delta", "\"Delta\" <> 0");
            t.HasCheckConstraint("gift_voucher_ledger_balance", "\"BalanceAfter\" >= 0");
        });
    }
}
