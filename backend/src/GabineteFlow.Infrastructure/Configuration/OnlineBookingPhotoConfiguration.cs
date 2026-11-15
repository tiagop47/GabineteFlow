using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class OnlineBookingPhotoConfiguration : IEntityTypeConfiguration<OnlineBookingPhoto>
{
    public void Configure(EntityTypeBuilder<OnlineBookingPhoto> builder)
    {
        builder.ToTable(
            "OnlineBookingPhotos",
            table =>
            {
                table.HasCheckConstraint(
                    "online_booking_photo_size",
                    "\"Png\" IS NULL OR octet_length(\"Png\") BETWEEN 1 AND 163840"
                );
                table.HasCheckConstraint(
                    "online_booking_photo_published",
                    "NOT \"Published\" OR \"Png\" IS NOT NULL"
                );
            }
        );
        builder.HasKey(x => new { x.ClinicId, x.PractitionerId });
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder
            .HasOne<Practitioner>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.PractitionerId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}
