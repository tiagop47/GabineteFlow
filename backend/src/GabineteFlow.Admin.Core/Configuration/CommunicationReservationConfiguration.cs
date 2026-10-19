using GabineteFlow.Admin.Core.Safety;
using GabineteFlow.Admin.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Admin.Core.Configuration;

public sealed class CommunicationReservationConfiguration : IEntityTypeConfiguration<CommunicationReservation>
{
    public void Configure(EntityTypeBuilder<CommunicationReservation> builder)
    {
        builder.ToTable("communication_reservations", "admin");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Channel).HasMaxLength(5).IsRequired();
        builder.Property(x => x.RecipientKey).HasMaxLength(64).IsRequired();
        builder.Property(x => x.ClientKey).HasMaxLength(64);
        builder.Property(x => x.EventKey).HasMaxLength(64).IsRequired();
        builder
            .HasIndex(x => new
            {
                x.OrganizationId,
                x.Channel,
                x.RecipientKey,
                x.EventKey,
            })
            .IsUnique();
        builder
            .HasIndex(x => new
            {
                x.OrganizationId,
                x.Channel,
                x.ClientKey,
                x.EventKey,
            })
            .IsUnique();
        builder
            .HasOne<Organization>()
            .WithMany()
            .HasForeignKey(x => x.OrganizationId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
