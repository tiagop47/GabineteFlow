using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class CatalogTypeConfiguration : IEntityTypeConfiguration<CatalogType>
{
    public void Configure(EntityTypeBuilder<CatalogType> builder)
    {
        ClinicEntityConfiguration.Configure(builder);
        builder.Property(x => x.Name).HasMaxLength(100);
        builder.Property(x => x.Kind).HasMaxLength(20);
        builder.Property(x => x.Description).HasMaxLength(CatalogType.DescriptionMaxLength);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder
            .HasIndex(x => new
            {
                x.ClinicId,
                x.Kind,
                x.Name,
            })
            .IsUnique();
        builder.ToTable(t =>
            t.HasCheckConstraint("catalog_type_kind", "\"Kind\" IN ('Service', 'Practitioner')")
        );
    }
}
