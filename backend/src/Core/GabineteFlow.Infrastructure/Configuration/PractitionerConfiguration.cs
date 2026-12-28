using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class PractitionerConfiguration : IEntityTypeConfiguration<Practitioner>
{
    public void Configure(EntityTypeBuilder<Practitioner> builder)
    {
        ClinicEntityConfiguration.Configure(builder);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder
            .HasOne<CatalogType>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.TypeId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.Property(x => x.Name).HasMaxLength(100);
    }
}
