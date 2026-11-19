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
        builder.Property(x => x.PaymentRecorded).HasDefaultValue(false);
        builder.Property(x => x.ClinicalAccessAuthorized).HasDefaultValue(false);
        builder.Property(x => x.Attendance).HasMaxLength(20).HasDefaultValue("Expected");
        builder.Property(x => x.Origin).HasMaxLength(20).HasDefaultValue("Staff");
        builder.Property(x => x.PendingApproval).HasDefaultValue(false);
        builder.Property(x => x.PortalRequestOwnerId).HasMaxLength(450);
        builder
            .HasIndex(x => new
            {
                x.ClinicId,
                x.PortalRequestOwnerId,
                x.StartsAt,
                x.Id,
            })
            .HasFilter("\"PortalRequestOwnerId\" IS NOT NULL");
        // Reception queue of online requests to accept or decline.
        builder
            .HasIndex(x => new { x.ClinicId, x.StartsAt })
            .HasFilter("\"PendingApproval\"")
            .HasDatabaseName("IX_Appointments_PendingOnline");
        builder
            .HasOne<Equipment>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.EquipmentId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder
            .HasOne<StaffMember>()
            .WithMany()
            .HasForeignKey(x => new { x.StaffOrganizationId, x.StaffMemberId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder
            .HasOne<ClinicOrganization>()
            .WithMany()
            .HasForeignKey(x => new { x.StaffOrganizationId, x.ClinicId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.ClinicId })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new
        {
            x.StaffOrganizationId,
            x.StaffMemberId,
            x.StartsAt,
        });
        // Organization-wide month counts (communications summary, admin metrics).
        builder.HasIndex(x => new { x.OrganizationId, x.StartsAt });
        OrganizationPatientConfiguration.Configure(builder, nameof(Appointment.Patient));
        builder
            .HasOne<Service>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.ServiceId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder
            .HasOne(x => x.Practitioner)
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
                "appointment_attendance",
                "\"Attendance\" IN ('Expected','Arrived','InService')"
            );
            t.HasCheckConstraint(
                "appointment_origin",
                "\"Origin\" IN ('Staff','Online') AND (NOT \"PendingApproval\" OR \"Origin\" = 'Online')"
            );
            t.HasCheckConstraint(
                "appointment_staff_pair",
                "(\"StaffOrganizationId\" IS NULL) = (\"StaffMemberId\" IS NULL)"
            );
            t.HasCheckConstraint(
                "appointment_status",
                "\"Status\" IN ('Scheduled','Confirmed','Completed','Cancelled','NoShow')"
            );
        });
    }
}
