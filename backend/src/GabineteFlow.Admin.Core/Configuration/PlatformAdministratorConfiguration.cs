using GabineteFlow.Admin.Core.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Admin.Core.Configuration;

public sealed class PlatformAdministratorConfiguration : IEntityTypeConfiguration<PlatformAdministrator>
{
    public void Configure(EntityTypeBuilder<PlatformAdministrator> builder)
    {
        builder.ToTable("platform_administrators", "admin");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Username).HasMaxLength(256).IsRequired();
        builder.Property(x => x.NormalizedUsername).HasMaxLength(256).IsRequired();
        builder.HasIndex(x => x.NormalizedUsername).IsUnique();
        builder.Property(x => x.PasswordHash).HasMaxLength(1024).IsRequired();
        builder.Property(x => x.SecurityStamp).HasMaxLength(64).IsRequired();
    }
}
