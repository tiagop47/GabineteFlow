using GabineteFlow.Admin.Core.Credits;
using GabineteFlow.Admin.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Admin.Core.Configuration;

public sealed class SmsWalletConfiguration : IEntityTypeConfiguration<SmsWallet>
{
    public void Configure(EntityTypeBuilder<SmsWallet> builder)
    {
        builder.ToTable("sms_wallets", "admin");
        builder.HasKey(x => x.OrganizationId);
        builder.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class SmsLedgerEntryConfiguration : IEntityTypeConfiguration<SmsLedgerEntry>
{
    public void Configure(EntityTypeBuilder<SmsLedgerEntry> builder)
    {
        builder.ToTable(
            "sms_ledger",
            "admin",
            t => t.HasCheckConstraint("sms_ledger_amount", "\"Amount\" <> 0 OR \"Kind\" = 'Settle'")
        );
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(10);
        builder.Property(x => x.Reason).HasMaxLength(200).IsRequired();
        builder.Property(x => x.ActorId).HasMaxLength(450).IsRequired();
        builder.HasIndex(x => new { x.OrganizationId, x.At });
        builder.HasIndex(x => new { x.MessageId, x.Kind }).IsUnique().HasFilter("\"MessageId\" IS NOT NULL");
        builder.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
    }
}
