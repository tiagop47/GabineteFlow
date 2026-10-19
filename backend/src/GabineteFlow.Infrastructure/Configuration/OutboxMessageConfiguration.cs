using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        ClinicEntityConfiguration.Configure(builder);
        builder.ToTable("outbox_messages");
        builder.Property(x => x.OrganizationId).IsRequired();
        builder.Property(x => x.Channel).HasMaxLength(10).IsRequired();
        builder.Property(x => x.Recipient).HasMaxLength(256).IsRequired();
        builder.Property(x => x.RecipientName).HasMaxLength(200);
        builder.Property(x => x.Subject).HasMaxLength(300);
        builder.Property(x => x.Content).IsRequired();
        builder.Property(x => x.EventKey).HasMaxLength(200).IsRequired();
        builder.Property(x => x.MessageType).HasMaxLength(50).IsRequired();
        builder.Property(x => x.Status).HasConversion<int>().IsRequired();
        builder.Property(x => x.LastError).HasMaxLength(2000);
        builder.Property(x => x.ExternalMessageId).HasMaxLength(200);
        builder.Property(x => x.Purpose).HasMaxLength(20).HasDefaultValue("transactional");
        builder.ToTable(t => t.HasCheckConstraint("outbox_purpose", "\"Purpose\" IN ('transactional','promotional')"));
        // Pending reminders of one appointment are cancelled when it moves or is cancelled.
        builder.HasIndex(x => new { x.AppointmentId, x.Status }).HasFilter("\"AppointmentId\" IS NOT NULL");

        builder.HasIndex(x => new { x.Status, x.NextAttemptAt });
        builder
            .HasIndex(x => new
            {
                x.OrganizationId,
                x.Channel,
                x.EventKey,
            })
            .IsUnique();
        builder
            .HasOne<ClinicOrganization>()
            .WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.ClinicId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.ClinicId })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ClinicId, x.CreatedAt });
        builder.HasIndex(x => x.CreatedAt);
    }
}
