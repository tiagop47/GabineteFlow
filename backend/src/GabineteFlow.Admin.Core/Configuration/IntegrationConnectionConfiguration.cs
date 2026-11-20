using GabineteFlow.Admin.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Admin.Core.Configuration;

public sealed class IntegrationConnectionConfiguration : IEntityTypeConfiguration<IntegrationConnection>
{
    public void Configure(EntityTypeBuilder<IntegrationConnection> builder)
    {
        builder.ToTable("integration_connections", "admin");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Name).HasMaxLength(100).IsRequired();
        builder.Property(x => x.Provider).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.EncryptedConfiguration).HasMaxLength(4000).IsRequired();
        builder.Property(x => x.Status).HasMaxLength(30);
        builder.Property(x => x.LastError).HasMaxLength(1000);
        builder.Property(x => x.Version).IsConcurrencyToken().HasDefaultValue(1);
        builder.HasIndex(x => x.OrganizationId, "IX_integration_connections_OrganizationId");
        builder
            .HasIndex(x => x.OrganizationId, "IX_integration_connections_ActiveUSenditPerOrg")
            .IsUnique()
            .HasFilter("\"Provider\" = 'USendit' AND \"Status\" <> 'Archived'");
    }
}
