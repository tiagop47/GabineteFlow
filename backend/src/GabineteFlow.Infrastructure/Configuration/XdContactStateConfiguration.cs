using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class XdContactStateConfiguration : IEntityTypeConfiguration<XdContactState>
{
    public void Configure(EntityTypeBuilder<XdContactState> builder)
    {
        ClinicEntityConfiguration.Configure(builder);
        builder.Property(x => x.Field).HasConversion<string>().HasMaxLength(10);
        builder.Property(x => x.Issue).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Synced).HasMaxLength(255);
        builder.Property(x => x.IssueXdValue).HasMaxLength(255);
        builder.Property(x => x.WrittenValue).HasMaxLength(255);
        builder.Property(x => x.PreviousXdValue).HasMaxLength(255);
        builder.Property(x => x.StampBefore).HasMaxLength(40);
        builder.Property(x => x.WrittenStamp).HasMaxLength(40);
        builder.Property(x => x.Version).IsConcurrencyToken().HasDefaultValue(1);
        builder.Ignore(x => x.ExpectedVersion);
        // Anonymization deletes the link: these values must go with it.
        builder
            .HasOne(x => x.Reference)
            .WithMany(x => x.ContactStates)
            .HasForeignKey(x => x.ReferenceId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.ReferenceId, x.Field }).IsUnique();
        builder.HasIndex(x => new { x.ClinicId, x.Issue });
    }
}
