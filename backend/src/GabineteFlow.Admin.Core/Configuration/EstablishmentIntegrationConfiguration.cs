using GabineteFlow.Admin.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Admin.Core.Configuration;

public sealed class EstablishmentIntegrationConfiguration : IEntityTypeConfiguration<EstablishmentIntegration>
{
    public void Configure(EntityTypeBuilder<EstablishmentIntegration> builder)
    {
        builder.ToTable("establishment_integrations", "admin");
        builder.HasKey(x => new { x.EstablishmentId, x.IntegrationConnectionId });
        builder
            .HasIndex(x => x.EstablishmentId)
            .IsUnique()
            .HasDatabaseName("IX_establishment_integrations_EstablishmentId");
    }
}
