using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class XdSyncLeaseConfiguration : IEntityTypeConfiguration<XdSyncLease>
{
    public void Configure(EntityTypeBuilder<XdSyncLease> builder)
    {
        builder.ToTable("XdSyncLeases");
        builder.HasKey(x => new { x.OrganizationId, x.ConnectionId });
        builder.Property(x => x.OwnerId).HasMaxLength(100).IsRequired();
        builder.HasIndex(x => x.ExpiresAt);
    }
}
