using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class IdempotencyRecordConfiguration : IEntityTypeConfiguration<IdempotencyRecord>
{
    public void Configure(EntityTypeBuilder<IdempotencyRecord> builder)
    {
        ClinicEntityConfiguration.Configure(builder);
        builder.Property(x => x.Key).HasMaxLength(100);
        builder.Property(x => x.ActorId).HasMaxLength(450);
        builder.Property(x => x.RequestHash).HasMaxLength(64);
        builder.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
        builder.HasIndex(x => x.CreatedAt);
        builder
            .HasIndex(x => new
            {
                x.ClinicId,
                x.ActorId,
                x.Key,
            })
            .IsUnique();
        builder
            .HasOne<Appointment>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.AppointmentId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}
