using GabineteFlow.Domain.Entities;
using GabineteFlow.Scheduling.Availability;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class PractitionerAvailabilityConfiguration : IEntityTypeConfiguration<PractitionerAvailability>
{
    public void Configure(EntityTypeBuilder<PractitionerAvailability> builder)
    {
        builder.ToTable("PractitionerAvailability");
        builder.HasKey(x => new { x.ClinicId, x.PractitionerId });
        builder
            .HasOne<Practitioner>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.PractitionerId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder.Property(x => x.TimeZone).HasMaxLength(80);
        builder.Property(x => x.WindowsJson).HasColumnType("jsonb");
        builder.Property(x => x.ClosedDatesJson).HasColumnType("jsonb");
        builder.Ignore(x => x.Windows);
        builder.Ignore(x => x.ClosedDates);
    }
}
