using GabineteFlow.Admin.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Admin.Core.Configuration;

public sealed class OrganizationLeaderConfiguration : IEntityTypeConfiguration<OrganizationLeader>
{
    public void Configure(EntityTypeBuilder<OrganizationLeader> builder)
    {
        builder.ToTable("organization_leaders", "admin");
        builder.HasKey(x => new { x.OrganizationId, x.UserId });
        builder.Property(x => x.UserId).HasMaxLength(100);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder.HasIndex(x => new { x.UserId, x.Active });
        builder
            .HasOne<Organization>()
            .WithMany()
            .HasForeignKey(x => x.OrganizationId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
