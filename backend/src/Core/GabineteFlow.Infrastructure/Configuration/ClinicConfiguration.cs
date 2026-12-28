using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class ClinicConfiguration : IEntityTypeConfiguration<Clinic>
{
    public void Configure(EntityTypeBuilder<Clinic> builder)
    {
        builder.Property(x => x.Name).HasMaxLength(100);
        builder.Property(x => x.TimeZone).HasMaxLength(80);
        builder.Property(x => x.TicketWidthMm).HasDefaultValue(80);
        builder.Property(x => x.Version).IsConcurrencyToken().HasDefaultValue(1);
        builder.ToTable(table =>
            table.HasCheckConstraint("CK_Clinics_TicketWidthMm", "\"TicketWidthMm\" BETWEEN 40 AND 210")
        );
    }
}
