using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        ClinicEntityConfiguration.Configure(builder);
        builder.Property(x => x.ActorId).HasMaxLength(450);
        builder.Property(x => x.Action).HasMaxLength(100);
        builder.HasIndex(x => new { x.ClinicId, x.At });
    }
}
