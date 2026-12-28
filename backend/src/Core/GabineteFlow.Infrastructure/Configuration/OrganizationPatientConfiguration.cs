using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

internal static class OrganizationPatientConfiguration
{
    public static void Configure<T>(EntityTypeBuilder<T> builder, string? patientNavigation = null)
        where T : ClinicEntity
    {
        builder.Property<Guid>("OrganizationId");
        builder
            .HasOne<Patient>(patientNavigation)
            .WithMany()
            .HasForeignKey("OrganizationId", "PatientId")
            .HasPrincipalKey(nameof(Patient.OrganizationId), nameof(Patient.Id))
            .OnDelete(DeleteBehavior.Restrict);
        builder
            .HasOne<ClinicOrganization>()
            .WithMany()
            .HasForeignKey("OrganizationId", "ClinicId")
            .HasPrincipalKey(nameof(ClinicOrganization.OrganizationId), nameof(ClinicOrganization.ClinicId))
            .OnDelete(DeleteBehavior.Restrict);
    }
}
