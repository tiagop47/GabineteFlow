using GabineteFlow.Admin.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Admin.Core.Configuration;

public sealed class EstablishmentAccessConfiguration : IEntityTypeConfiguration<EstablishmentAccess>
{
    public void Configure(EntityTypeBuilder<EstablishmentAccess> builder)
    {
        builder.ToTable("establishment_accesses", "admin");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.UserId).HasMaxLength(100).IsRequired();
        builder.Property(x => x.Version).IsConcurrencyToken().HasDefaultValue(1);
        builder.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
        builder.HasIndex(x => new { x.EstablishmentId, x.UserId }).IsUnique();
        builder.HasIndex(x => new
        {
            x.OrganizationId,
            x.UserId,
            x.Active,
        });
        builder.HasIndex(x => new { x.UserId, x.Active });
        builder
            .HasOne<Establishment>()
            .WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.EstablishmentId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}
