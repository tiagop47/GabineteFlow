using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class OnlineBookingCoverPhotoConfiguration : IEntityTypeConfiguration<OnlineBookingCoverPhoto>
{
    public void Configure(EntityTypeBuilder<OnlineBookingCoverPhoto> builder)
    {
        builder.ToTable(
            "OnlineBookingCoverPhotos",
            table =>
            {
                table.HasCheckConstraint(
                    "online_booking_cover_photo_size",
                    "\"Png\" IS NULL OR octet_length(\"Png\") BETWEEN 1 AND 163840"
                );
            }
        );
        builder.HasKey(x => x.ClinicId);
        builder.HasOne<Clinic>().WithMany().HasForeignKey(x => x.ClinicId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(x => x.Version).IsConcurrencyToken();
    }
}
