using GabineteFlow.Admin.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Admin.Core.Configuration;

public sealed class SubscriptionModuleConfiguration : IEntityTypeConfiguration<SubscriptionModule>
{
    public void Configure(EntityTypeBuilder<SubscriptionModule> builder)
    {
        builder.ToTable("subscription_modules", "admin");
        builder.ToTable(t =>
            t.HasCheckConstraint(
                "module_organization_scope",
                "NOT \"Active\" OR (\"Scope\" = 'Organization' AND \"EstablishmentId\" IS NULL)"
            )
        );
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ModuleCode).HasMaxLength(50).IsRequired();
        builder.Property(x => x.Scope).HasConversion<string>().HasMaxLength(20);
        builder
            .HasIndex(x => new
            {
                x.SubscriptionId,
                x.ModuleCode,
                x.EstablishmentId,
            })
            .IsUnique()
            .AreNullsDistinct(false);
        builder
            .HasOne<Subscription>()
            .WithMany()
            .HasForeignKey(x => x.SubscriptionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
