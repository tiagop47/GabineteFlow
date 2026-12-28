using GabineteFlow.Domain.Entities;
using GabineteFlow.Scheduling.SmartScheduling;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class WaitlistEntryConfiguration : IEntityTypeConfiguration<WaitlistEntry>
{
    public void Configure(EntityTypeBuilder<WaitlistEntry> b)
    {
        b.ToTable(
            "WaitlistEntries",
            t =>
            {
                t.HasCheckConstraint("waitlist_window", "\"LatestEnd\" > \"EarliestStart\"");
                t.HasCheckConstraint(
                    "waitlist_state",
                    "(\"Status\" IN ('Waiting','Cancelled') AND \"AppointmentId\" IS NULL) OR (\"Status\" = 'Booked' AND \"AppointmentId\" IS NOT NULL)"
                );
            }
        );
        b.HasKey(x => x.Id);
        b.Property(x => x.Version).IsConcurrencyToken();
        b.Property(x => x.Status).HasMaxLength(12);
        b.HasIndex(x => new
        {
            x.ClinicId,
            x.Status,
            x.RequestedAt,
        });
        b.HasIndex(x => new
            {
                x.ClinicId,
                x.PatientId,
                x.ServiceId,
            })
            .IsUnique()
            .HasFilter("\"Status\" = 'Waiting'");
        b.HasOne<Clinic>().WithMany().HasForeignKey(x => x.ClinicId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Patient>()
            .WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.PatientId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Service>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.ServiceId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Practitioner>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.PreferredPractitionerId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Appointment>()
            .WithMany()
            .HasForeignKey(x => x.AppointmentId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
