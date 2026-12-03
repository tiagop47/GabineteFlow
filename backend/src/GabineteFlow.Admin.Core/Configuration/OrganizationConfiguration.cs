using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Rules;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Admin.Core.Configuration;

public sealed class OrganizationConfiguration : IEntityTypeConfiguration<Organization>
{
    public void Configure(EntityTypeBuilder<Organization> builder)
    {
        builder.ToTable("organizations", "admin");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.LegalName).HasMaxLength(150).IsRequired();
        builder.Property(x => x.TradeName).HasMaxLength(150);
        builder.Property(x => x.VatNumber).HasMaxLength(30);
        builder.Property(x => x.SupportDisplayName).HasMaxLength(SupportContactRules.DisplayNameMax);
        builder.Property(x => x.SupportPhone).HasMaxLength(16);
        builder.Property(x => x.SupportWhatsApp).HasMaxLength(16);
        builder.Property(x => x.SupportEmail).HasMaxLength(SupportContactRules.EmailMax);
        builder.Property(x => x.SupportSchedule).HasMaxLength(SupportContactRules.ScheduleMax);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Version).IsConcurrencyToken().HasDefaultValue(1);
        builder.HasIndex(x => x.VatNumber);
    }
}
