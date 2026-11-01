using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class CashOpeningConfiguration : IEntityTypeConfiguration<CashOpening>
{
    public void Configure(EntityTypeBuilder<CashOpening> builder)
    {
        OrganizationOwnedConfiguration.Configure(builder);
        builder.Property(x => x.Amount).HasPrecision(8, 2);
        builder.Property(x => x.SuggestedAmount).HasPrecision(12, 2);
        builder.Property(x => x.OpenedBy).HasMaxLength(450);
        // Two openings of one day would count the float twice.
        builder.HasIndex(x => new { x.ClinicId, x.Date }).IsUnique();
        builder.ToTable(t => t.HasCheckConstraint("cash_opening_amount", "\"Amount\" >= 0"));
    }
}
