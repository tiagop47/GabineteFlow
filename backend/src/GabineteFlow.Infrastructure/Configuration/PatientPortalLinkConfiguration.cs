using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

internal sealed class PatientPortalLinkConfiguration : IEntityTypeConfiguration<PatientPortalLink>
{
    public void Configure(EntityTypeBuilder<PatientPortalLink> builder)
    {
        builder.HasKey(x => new { x.ClinicId, x.ContactHash });
        builder.Property(x => x.ContactHash).HasMaxLength(64);
        builder.Property(x => x.TokenHash).HasMaxLength(64);
        builder.HasIndex(x => new { x.ClinicId, x.TokenHash }).IsUnique();
        builder.HasIndex(x => x.ExpiresAt);
        builder.HasOne<Clinic>().WithMany().HasForeignKey(x => x.ClinicId).OnDelete(DeleteBehavior.Cascade);
    }
}
