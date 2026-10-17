using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class ClinicalRecordConfiguration : IEntityTypeConfiguration<ClinicalRecord>
{
    public void Configure(EntityTypeBuilder<ClinicalRecord> builder)
    {
        ClinicEntityConfiguration.Configure(builder);
        builder.Property(x => x.PractitionerName).HasMaxLength(100).IsRequired();
        builder.Property(x => x.Type).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.Title).HasMaxLength(150).IsRequired();
        builder.Property(x => x.Notes).HasMaxLength(4000).IsRequired();
        builder.Property(x => x.Diagnosis).HasMaxLength(250);
        builder.Property(x => x.Prescription).HasMaxLength(1000);
        builder.Property(x => x.CreatedBy).HasMaxLength(100).IsRequired();

        builder.HasOne<Patient>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.PatientId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Practitioner>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.PractitionerId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.ClinicId, x.PatientId, x.RecordedAt });
        builder.HasIndex(x => new { x.ClinicId, x.AppointmentId });
    }
}
