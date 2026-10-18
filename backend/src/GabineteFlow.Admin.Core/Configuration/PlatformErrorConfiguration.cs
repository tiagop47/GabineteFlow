using GabineteFlow.Admin.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Admin.Core.Configuration;

public sealed class PlatformErrorConfiguration : IEntityTypeConfiguration<PlatformError>
{
    public void Configure(EntityTypeBuilder<PlatformError> builder)
    {
        builder.ToTable("platform_errors", "admin");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Message).HasMaxLength(2000).IsRequired();
        builder.Property(x => x.ExceptionType).HasMaxLength(200).IsRequired();
        builder.Property(x => x.StackTrace).HasColumnType("text");
        builder.Property(x => x.Path).HasMaxLength(500).IsRequired();
        builder.Property(x => x.HttpMethod).HasMaxLength(16).IsRequired();
        builder.Property(x => x.StatusCode).IsRequired();
        builder.Property(x => x.UserId).HasMaxLength(100);
        builder.Property(x => x.IpAddress).HasMaxLength(50);
        builder.Property(x => x.UserAgent).HasMaxLength(500);
        builder.Property(x => x.TraceId).HasMaxLength(100);
        builder.Property(x => x.ResolvedBy).HasMaxLength(100);
        builder.Property(x => x.ResolutionNotes).HasMaxLength(1000);

        builder.HasIndex(x => x.CreatedAt);
        builder.HasIndex(x => x.IsResolved);
        builder.HasIndex(x => x.OrganizationId);
        builder.HasIndex(x => new { x.IsResolved, x.CreatedAt });
    }
}
