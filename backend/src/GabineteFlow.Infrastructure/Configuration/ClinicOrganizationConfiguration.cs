using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class ClinicOrganizationConfiguration : IEntityTypeConfiguration<ClinicOrganization>
{
    public void Configure(EntityTypeBuilder<ClinicOrganization> builder)
    {
        builder.ToTable("ClinicOrganizations");
        builder.HasKey(x => x.ClinicId);
        builder.HasAlternateKey(x => new { x.OrganizationId, x.ClinicId });
        builder.HasOne<Clinic>().WithMany().HasForeignKey(x => x.ClinicId).OnDelete(DeleteBehavior.Restrict);
    }
}
