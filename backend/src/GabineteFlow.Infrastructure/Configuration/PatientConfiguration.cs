using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class PatientConfiguration : IEntityTypeConfiguration<Patient>
{
    public void Configure(EntityTypeBuilder<Patient> builder)
    {
        builder.HasKey(x => x.Id);
        builder.HasAlternateKey(x => new { x.OrganizationId, x.Id });
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder.Property(x => x.Name).HasMaxLength(100);
        builder.Property(x => x.Email).HasMaxLength(254);
        builder.Property(x => x.Phone).HasMaxLength(30);
        builder.Property(x => x.TaxNumber).HasMaxLength(30);
        builder.HasIndex(x => new { x.OrganizationId, x.Name });
        builder.HasIndex(x => new { x.OrganizationId, x.TaxNumber }).IsUnique().HasFilter("\"TaxNumber\" IS NOT NULL");
        builder.ToTable(t => t.HasCheckConstraint("patient_tax_normalized",
            "\"TaxNumber\" IS NULL OR (\"TaxNumber\" <> '' AND \"TaxNumber\" = upper(regexp_replace(\"TaxNumber\", '[[:space:]./-]', '', 'g')))"));
    }
}
