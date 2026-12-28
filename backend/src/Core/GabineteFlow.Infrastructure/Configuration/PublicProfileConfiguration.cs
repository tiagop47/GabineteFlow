using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class PublicProfileConfiguration : IEntityTypeConfiguration<PublicProfile>
{
    public void Configure(EntityTypeBuilder<PublicProfile> builder)
    {
        builder.ToTable(
            "PublicProfiles",
            t =>
                t.HasCheckConstraint(
                    "public_profile_highlights",
                    $"cardinality(\"Highlights\") <= {PublicProfile.MaxHighlights}"
                )
        );
        builder.HasKey(x => x.ClinicId);
        builder.HasOne<Clinic>().WithMany().HasForeignKey(x => x.ClinicId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(x => x.Tagline).HasMaxLength(120);
        builder.Property(x => x.About).HasMaxLength(2000);
        builder.Property(x => x.AddressLine).HasMaxLength(200);
        builder.Property(x => x.PostalCode).HasMaxLength(20);
        builder.Property(x => x.City).HasMaxLength(100);
        builder.Property(x => x.Phone).HasMaxLength(30);
        builder.Property(x => x.Email).HasMaxLength(200);
        builder.Property(x => x.OpeningHours).HasMaxLength(500);
        builder.Property(x => x.Version).IsConcurrencyToken();
    }
}
