using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class EquipmentConfiguration : IEntityTypeConfiguration<Equipment>
{
    public void Configure(EntityTypeBuilder<Equipment> builder)
    {
        ClinicEntityConfiguration.Configure(builder);
        builder.ToTable(
            "Equipment",
            t => t.HasCheckConstraint("equipment_cleanup_minutes", """ "CleanupMinutes" BETWEEN 0 AND 60 """)
        );
        builder.Property(x => x.CleanupMinutes).HasDefaultValue(0);
        builder.Property(x => x.Name).HasMaxLength(100);
        builder.Property(x => x.InMaintenance).HasDefaultValue(false);
        builder.Property(x => x.PublicDescription).HasMaxLength(Equipment.PublicDescriptionMaxLength);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder.HasIndex(x => new { x.ClinicId, x.Name }).IsUnique();
    }
}
