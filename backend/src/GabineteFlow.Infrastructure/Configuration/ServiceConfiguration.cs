using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class ServiceConfiguration : IEntityTypeConfiguration<Service>
{
    public void Configure(EntityTypeBuilder<Service> builder)
    {
        ClinicEntityConfiguration.Configure(builder);
        builder.Property(x => x.OccupiesPractitioner).HasDefaultValue(true).HasSentinel(true);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder
            .HasOne<CatalogType>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.TypeId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder
            .HasOne<Equipment>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.EquipmentId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.Property(x => x.Name).HasMaxLength(100);
        builder.Property(x => x.Description).HasMaxLength(Service.DescriptionMaxLength);
        builder.Property(x => x.Price).HasPrecision(8, 2);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("service_duration", "\"DurationMinutes\" BETWEEN 5 AND 480");
            t.HasCheckConstraint("service_price", "\"Price\" >= 0");
            t.HasCheckConstraint(
                "service_practitioner_or_equipment",
                """ "OccupiesPractitioner" OR "EquipmentId" IS NOT NULL """
            );
        });
    }
}
