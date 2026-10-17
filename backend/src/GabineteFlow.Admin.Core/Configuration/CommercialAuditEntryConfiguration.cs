using GabineteFlow.Admin.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Admin.Core.Configuration;

public sealed class CommercialAuditEntryConfiguration : IEntityTypeConfiguration<CommercialAuditEntry>
{
    public void Configure(EntityTypeBuilder<CommercialAuditEntry> builder)
    {
        builder.ToTable("commercial_audit_entries", "admin");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ActorId).HasMaxLength(100).IsRequired();
        builder.Property(x => x.Action).HasMaxLength(100).IsRequired();
        builder.Property(x => x.TargetType).HasMaxLength(50).IsRequired();
        builder.Property(x => x.Details).HasMaxLength(2000);
        builder.HasIndex(x => x.CreatedAt);
        builder.HasIndex(x => x.TargetId);
    }
}
