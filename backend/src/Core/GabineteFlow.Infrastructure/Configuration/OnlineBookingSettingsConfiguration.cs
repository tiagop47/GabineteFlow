using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class OnlineBookingSettingsConfiguration : IEntityTypeConfiguration<OnlineBookingSettings>
{
    public void Configure(EntityTypeBuilder<OnlineBookingSettings> builder)
    {
        builder.ToTable(
            "OnlineBookingSettings",
            t =>
            {
                t.HasCheckConstraint(
                    "online_booking_notice",
                    "\"MinNoticeHours\" BETWEEN 0 AND 168 AND \"MaxDaysAhead\" BETWEEN 1 AND 180"
                );
                t.HasCheckConstraint("online_booking_slug", "\"Slug\" ~ '^[a-z0-9][a-z0-9-]{1,58}[a-z0-9]$'");
            }
        );
        builder.HasKey(x => x.ClinicId);
        builder.HasOne<Clinic>().WithMany().HasForeignKey(x => x.ClinicId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(x => x.Slug).HasMaxLength(60);
        builder.HasIndex(x => x.Slug).IsUnique();
        builder.Property(x => x.Intro).HasMaxLength(300);
        builder.Property(x => x.PrivacyNotice).HasMaxLength(OnlineBookingSettings.PrivacyNoticeMaxLength);
        builder.Property(x => x.Version).IsConcurrencyToken();
    }
}
