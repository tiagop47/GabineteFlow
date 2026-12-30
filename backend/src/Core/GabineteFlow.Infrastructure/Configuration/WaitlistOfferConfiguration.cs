using GabineteFlow.Domain.Entities;
using GabineteFlow.Scheduling.SmartScheduling;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class WaitlistOfferConfiguration : IEntityTypeConfiguration<WaitlistOffer>
{
    public void Configure(EntityTypeBuilder<WaitlistOffer> b)
    {
        ClinicEntityConfiguration.Configure(b);
        b.ToTable(
            "WaitlistOffers",
            t =>
            {
                t.HasCheckConstraint(
                    "waitlist_offer_window",
                    """ "EndsAt" > "StartsAt" AND "ExpiresAtUtc" > "CreatedAtUtc" AND "ExpiresAtUtc" <= "StartsAt" """
                );
                t.HasCheckConstraint(
                    "waitlist_offer_state",
                    """
                    "Status" IN ('Pending','Claimed','Declined','Expired','Cancelled')
                    AND ("Status" = 'Claimed') = ("AppointmentId" IS NOT NULL)
                    AND ("Status" = 'Claimed') = ("ClaimedAtUtc" IS NOT NULL)
                    AND ("Status" = 'Declined') = ("DeclinedAtUtc" IS NOT NULL)
                    """
                );
                t.HasCheckConstraint(
                    "waitlist_offer_email",
                    """
                    "EmailDeliveryStatus" IN ('NotAttempted','Sent','Failed','NoEmail')
                    AND ("EmailDeliveryStatus" = 'Sent') = ("EmailSentAtUtc" IS NOT NULL)
                    """
                );
            }
        );
        b.Property(x => x.Status).HasMaxLength(12);
        b.Property(x => x.EmailDeliveryStatus).HasMaxLength(16);
        b.Property(x => x.Version).IsConcurrencyToken();
        b.HasIndex(x => new
        {
            x.ClinicId,
            x.Status,
            x.ExpiresAtUtc,
        });
        b.HasIndex(x => new
        {
            x.ClinicId,
            x.WaitlistEntryId,
            x.CreatedAtUtc,
        });
        b.HasIndex(x => new
            {
                x.ClinicId,
                x.WaitlistEntryId,
                x.PractitionerId,
                x.StartsAt,
            })
            .IsUnique()
            .HasFilter("\"Status\" = 'Pending'");
        b.HasOne<WaitlistEntry>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.WaitlistEntryId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Service>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.ServiceId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Practitioner>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.PractitionerId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Equipment>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.EquipmentId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Appointment>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.AppointmentId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Appointment>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.VacancyId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}
