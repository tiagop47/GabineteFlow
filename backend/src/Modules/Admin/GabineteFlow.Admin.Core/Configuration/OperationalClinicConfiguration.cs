using GabineteFlow.Admin.Core.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Admin.Core.Configuration;

public sealed class OperationalClinicConfiguration : IEntityTypeConfiguration<OperationalClinic>
{
    public void Configure(EntityTypeBuilder<OperationalClinic> builder)
    {
        builder.ToTable("Clinics", "public", t => t.ExcludeFromMigrations());
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Name).HasMaxLength(100).IsRequired();
        builder.Property(x => x.TimeZone).HasMaxLength(80).IsRequired();
        builder.Property(x => x.Version).IsConcurrencyToken().HasDefaultValue(1);
    }
}
