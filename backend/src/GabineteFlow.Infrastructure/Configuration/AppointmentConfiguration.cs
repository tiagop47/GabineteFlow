using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class AppointmentConfiguration : IEntityTypeConfiguration<Appointment>
{
    public void Configure(EntityTypeBuilder<Appointment> builder)
    {
        ClinicEntityConfiguration.Configure(builder);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.ExpectedPrice).HasPrecision(8, 2);
        builder.Property(x => x.ServiceName).HasMaxLength(100);
        builder.Property(x => x.AdministrativeNotes).HasMaxLength(1000);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder
            .HasOne<Patient>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.PatientId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder
            .HasOne<Service>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.ServiceId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder
            .HasOne<Practitioner>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.PractitionerId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new
        {
            x.ClinicId,
            x.PractitionerId,
            x.StartsAt,
        });
        builder.HasIndex(x => new
        {
            x.ClinicId,
            x.PatientId,
            x.StartsAt,
        });
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("appointment_interval", "\"EndsAt\" > \"StartsAt\"");
            t.HasCheckConstraint("appointment_price", "\"ExpectedPrice\" >= 0");
            t.HasCheckConstraint(
                "appointment_status",
                "\"Status\" IN ('Scheduled','Confirmed','Completed','Cancelled','NoShow')"
            );
        });
    }
}
