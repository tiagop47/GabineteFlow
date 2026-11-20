using GabineteFlow.Admin.Domain.Entities;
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
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Version).IsConcurrencyToken().HasDefaultValue(1);
        builder.HasIndex(x => x.VatNumber);
    }
}
