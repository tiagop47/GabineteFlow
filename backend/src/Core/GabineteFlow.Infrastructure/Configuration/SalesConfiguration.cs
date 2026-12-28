using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

internal static class OrganizationOwnedConfiguration
{
    public static void Configure<T>(EntityTypeBuilder<T> builder)
        where T : ClinicEntity
    {
        ClinicEntityConfiguration.Configure(builder);
        builder.Property<Guid>("OrganizationId");
        builder
            .HasOne<ClinicOrganization>()
            .WithMany()
            .HasForeignKey("OrganizationId", nameof(ClinicEntity.ClinicId))
            .HasPrincipalKey(x => new { x.OrganizationId, x.ClinicId })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class ArticleFamilyConfiguration : IEntityTypeConfiguration<ArticleFamily>
{
    public void Configure(EntityTypeBuilder<ArticleFamily> builder)
    {
        OrganizationOwnedConfiguration.Configure(builder);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder.Property(x => x.Name).HasMaxLength(ArticleFamily.MaxNameLength);
        builder
            .HasOne<ArticleFamily>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.ParentId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder
            .HasIndex(x => new { x.ClinicId, x.XdGroupId })
            .IsUnique()
            .HasFilter("\"XdGroupId\" IS NOT NULL");
    }
}

public sealed class ArticleConfiguration : IEntityTypeConfiguration<Article>
{
    public void Configure(EntityTypeBuilder<Article> builder)
    {
        OrganizationOwnedConfiguration.Configure(builder);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder.Property(x => x.Code).HasMaxLength(Article.MaxCodeLength);
        builder.Property(x => x.Name).HasMaxLength(Article.MaxNameLength);
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Price).HasPrecision(8, 2);
        builder.Property(x => x.TaxRate).HasPrecision(5, 2);
        builder.Property(x => x.XdItemKey).HasMaxLength(Article.MaxCodeLength);
        builder
            .HasOne<ArticleFamily>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.FamilyId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder
            .HasIndex(x => new { x.ClinicId, x.XdItemKey })
            .IsUnique()
            .HasFilter("\"XdItemKey\" IS NOT NULL");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("article_kind", "\"Kind\" IN ('Product','Service')");
            t.HasCheckConstraint("article_price", "\"Price\" >= 0");
            t.HasCheckConstraint("article_tax_rate", "\"TaxRate\" BETWEEN 0 AND 100");
        });
    }
}

public sealed class SaleConfiguration : IEntityTypeConfiguration<Sale>
{
    public void Configure(EntityTypeBuilder<Sale> builder)
    {
        OrganizationOwnedConfiguration.Configure(builder);
        builder
            .HasOne(x => x.Patient)
            .WithMany()
            .HasForeignKey("OrganizationId", nameof(Sale.PatientId))
            .HasPrincipalKey(nameof(Patient.OrganizationId), nameof(Patient.Id))
            .OnDelete(DeleteBehavior.Restrict);
        builder.Property(x => x.Method).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Total).HasPrecision(8, 2);
        builder.Property(x => x.CreatedBy).HasMaxLength(450);
        builder.Property(x => x.IdempotencyKey).HasMaxLength(Sale.MaxIdempotencyKeyLength);
        builder.Property(x => x.VoidedBy).HasMaxLength(450);
        builder.Property(x => x.VoidReason).HasMaxLength(Sale.MaxVoidReasonLength);
        // Two voids of one sale must not both give the money back.
        builder.Property(x => x.VoidedAt).IsConcurrencyToken();
        builder
            .HasMany(x => x.Lines)
            .WithOne()
            .HasForeignKey(x => new { x.ClinicId, x.SaleId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder
            .HasIndex(x => new { x.ClinicId, x.IdempotencyKey })
            .IsUnique()
            .HasDatabaseName("IX_Sales_ClinicId_IdempotencyKey");
        builder.HasIndex(x => new { x.ClinicId, x.CreatedAt });
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("sale_total", "\"Total\" > 0");
            t.HasCheckConstraint(
                "sale_method",
                "\"Method\" IN ('Cash','Card','MbWay','BankTransfer','Other')"
            );
        });
    }
}

public sealed class SaleLineConfiguration : IEntityTypeConfiguration<SaleLine>
{
    public void Configure(EntityTypeBuilder<SaleLine> builder)
    {
        OrganizationOwnedConfiguration.Configure(builder);
        builder.Property(x => x.Code).HasMaxLength(Article.MaxCodeLength);
        builder.Property(x => x.Name).HasMaxLength(Article.MaxNameLength);
        builder.Property(x => x.UnitPrice).HasPrecision(8, 2);
        builder.Property(x => x.TaxRate).HasPrecision(5, 2);
        builder.Property(x => x.LineTotal).HasPrecision(8, 2);
        builder
            .HasOne<Article>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.ArticleId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t => t.HasCheckConstraint("sale_line_quantity", "\"Quantity\" BETWEEN 1 AND 999"));
    }
}
