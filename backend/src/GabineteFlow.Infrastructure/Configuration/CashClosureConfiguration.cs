using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class CashClosureConfiguration : IEntityTypeConfiguration<CashClosure>
{
    public void Configure(EntityTypeBuilder<CashClosure> builder)
    {
        ClinicEntityConfiguration.Configure(builder);
        builder.Property<Guid>("OrganizationId");
        builder
            .HasOne<ClinicOrganization>()
            .WithMany()
            .HasForeignKey("OrganizationId", nameof(CashClosure.ClinicId))
            .HasPrincipalKey(x => new { x.OrganizationId, x.ClinicId })
            .OnDelete(DeleteBehavior.Restrict);
        builder.Property(x => x.ClosedBy).HasMaxLength(450);
        builder.Property(x => x.CountedCash).HasPrecision(12, 2);
        builder.Property(x => x.CountedCard).HasPrecision(12, 2);
        builder.Property(x => x.CountedMbWay).HasPrecision(12, 2);
        builder.Property(x => x.ExpectedCash).HasPrecision(12, 2);
        builder.Property(x => x.ExpectedCard).HasPrecision(12, 2);
        builder.Property(x => x.ExpectedMbWay).HasPrecision(12, 2);
        builder.Property(x => x.Status).HasMaxLength(20);
        builder.Property(x => x.Notes).HasMaxLength(1000);
        builder.Property(x => x.ReopenedAt).IsConcurrencyToken();
        builder.Property(x => x.ReopenedBy).HasMaxLength(450);
        builder.Property(x => x.ReopenReason).HasMaxLength(CashClosure.MaxReasonLength);
        // Concurrent closes of the same day have one winner; reopened ones stay as history.
        builder
            .HasIndex(x => new { x.ClinicId, x.Date })
            .IsUnique()
            .HasFilter("\"ReopenedAt\" IS NULL")
            .HasDatabaseName("IX_CashClosures_OpenPerDay");
        builder.ToTable(t =>
            t.HasCheckConstraint(
                "cash_closure_status",
                "\"Status\" IN ('Exato','Quebra','Sobra','Divergente')"
            )
        );
    }
}
