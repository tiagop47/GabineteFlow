using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class AppointmentPreIntakeConfiguration : IEntityTypeConfiguration<AppointmentPreIntake>
{
    public void Configure(EntityTypeBuilder<AppointmentPreIntake> builder)
    {
        builder.ToTable(
            "AppointmentPreIntakes",
            t =>
            {
                t.HasCheckConstraint(
                    "pre_intake_state",
                    "(\"Status\" = 'Submitted' AND \"MainReason\" IS NOT NULL AND \"ConsentAcceptedAtUtc\" IS NOT NULL AND \"ConsentVersion\" IS NOT NULL) "
                        + "OR (\"Status\" IN ('Revoked','Anonymized','Purged') AND \"MainReason\" IS NULL "
                        + "AND \"AllergiesOrContraindications\" IS NULL AND \"CurrentMedicationOrConditions\" IS NULL "
                        + "AND \"AdditionalNotes\" IS NULL)"
                );
            }
        );
        builder.HasKey(x => new { x.ClinicId, x.Id });
        builder.HasOne<Clinic>().WithMany().HasForeignKey(x => x.ClinicId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.PortalRequestOwnerId).HasMaxLength(450);
        builder.Property(x => x.MainReason).HasMaxLength(1000);
        builder.Property(x => x.AllergiesOrContraindications).HasMaxLength(1000);
        builder.Property(x => x.CurrentMedicationOrConditions).HasMaxLength(1000);
        builder.Property(x => x.AdditionalNotes).HasMaxLength(1500);
        builder.Property(x => x.ConsentVersion).HasMaxLength(32);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder
            .HasIndex(x => new { x.ClinicId, x.AppointmentId })
            .IsUnique()
            .HasDatabaseName("IX_AppointmentPreIntakes_ClinicId_AppointmentId");
        builder
            .HasOne<Appointment>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.AppointmentId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder
            .HasOne<Patient>()
            .WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.PatientId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.OrganizationId, x.PatientId });
        builder
            .HasIndex(x => new { x.ClinicId, x.PortalRequestOwnerId })
            .HasFilter("\"PortalRequestOwnerId\" IS NOT NULL");
    }
}
