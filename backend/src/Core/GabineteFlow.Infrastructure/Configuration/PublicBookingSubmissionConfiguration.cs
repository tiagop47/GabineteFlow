using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class PublicBookingSubmissionConfiguration : IEntityTypeConfiguration<PublicBookingSubmission>
{
    public void Configure(EntityTypeBuilder<PublicBookingSubmission> builder)
    {
        ClinicEntityConfiguration.Configure(builder);
        builder.Property(x => x.Key).HasMaxLength(64).IsRequired();
        builder.Property(x => x.RequestHash).HasMaxLength(64).IsRequired();
        builder.Property(x => x.ReceiptJson).HasMaxLength(2000).IsRequired();
        builder.HasIndex(x => new { x.ClinicId, x.Key }).IsUnique();
        builder.HasIndex(x => x.CreatedAt);
    }
}
