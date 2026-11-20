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
        builder.Property(x => x.IsAnonymized).HasDefaultValue(false);
        builder.Property(x => x.ArchivedUtc);
        builder.Property(x => x.Name).HasMaxLength(100);
        builder.Property(x => x.Email).HasMaxLength(254);
        builder.Property(x => x.Phone).HasMaxLength(30);
        builder.Property(x => x.TaxNumber).HasMaxLength(30);
        builder.HasIndex(x => new { x.OrganizationId, x.Name });
        // ILIKE '%…%' cannot use a btree: trigram indexes keep the search fast with millions of patients.
        builder
            .HasIndex(x => x.Name)
            .HasDatabaseName("IX_Patients_Name_trgm")
            .HasMethod("gin")
            .HasOperators("gin_trgm_ops");
        builder
            .HasIndex(x => x.Phone)
            .HasDatabaseName("IX_Patients_Phone_trgm")
            .HasMethod("gin")
            .HasOperators("gin_trgm_ops");
        builder
            .HasIndex(x => x.TaxNumber)
            .HasDatabaseName("IX_Patients_TaxNumber_trgm")
            .HasMethod("gin")
            .HasOperators("gin_trgm_ops");
        builder.HasIndex(x => new { x.OrganizationId, x.CreatedAt });
        builder
            .HasIndex(x => new { x.OrganizationId, x.TaxNumber })
            .IsUnique()
            .HasFilter("\"TaxNumber\" IS NOT NULL");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint(
                "patient_anonymized",
                "NOT \"IsAnonymized\" OR (NOT \"Active\" AND \"Email\" IS NULL AND \"Phone\" IS NULL AND \"TaxNumber\" IS NULL AND \"BirthDate\" IS NULL)"
            );
            t.HasCheckConstraint(
                "patient_archived",
                "\"ArchivedUtc\" IS NULL OR (NOT \"Active\" AND NOT \"IsAnonymized\")"
            );
            t.HasCheckConstraint(
                "patient_tax_normalized",
                "\"TaxNumber\" IS NULL OR (\"TaxNumber\" <> '' AND \"TaxNumber\" = upper(regexp_replace(\"TaxNumber\", '[[:space:]./-]', '', 'g')))"
            );
        });
    }
}
