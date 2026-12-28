using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class PublicNewsConfiguration : IEntityTypeConfiguration<PublicNews>
{
    public void Configure(EntityTypeBuilder<PublicNews> builder)
    {
        builder.ToTable(
            "PublicNews",
            t =>
            {
                t.HasCheckConstraint("public_news_status", "\"Status\" IN ('Draft','Published','Withdrawn')");
                t.HasCheckConstraint(
                    "public_news_published_at",
                    "\"Status\" <> 'Published' OR \"PublishedAt\" IS NOT NULL"
                );
                t.HasCheckConstraint(
                    "public_news_title",
                    $"btrim(\"Title\") <> '' AND char_length(\"Title\") <= {PublicNews.TitleMaxLength}"
                );
                t.HasCheckConstraint(
                    "public_news_body",
                    $"btrim(\"Body\") <> '' AND char_length(\"Body\") <= {PublicNews.BodyMaxLength}"
                );
            }
        );
        builder.HasKey(x => x.Id);
        builder.HasOne<Clinic>().WithMany().HasForeignKey(x => x.ClinicId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(x => x.Title).HasMaxLength(PublicNews.TitleMaxLength).IsRequired();
        builder.Property(x => x.Body).HasMaxLength(PublicNews.BodyMaxLength).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder
            .HasIndex(x => new
            {
                x.ClinicId,
                x.PublishedAt,
                x.Id,
            })
            .IsDescending(false, true, true)
            .HasFilter("\"Status\" = 'Published'");
        builder
            .HasIndex(x => new
            {
                x.ClinicId,
                x.CreatedAt,
                x.Id,
            })
            .IsDescending(false, true, true);
    }
}
