using GabineteFlow.Communications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class CommunicationSettingsConfiguration : IEntityTypeConfiguration<CommunicationSettings>
{
    public void Configure(EntityTypeBuilder<CommunicationSettings> builder)
    {
        ClinicEntityConfiguration.Configure(builder);
        builder.ToTable(
            "CommunicationSettings",
            t => t.HasCheckConstraint("communication_reminder_hours", "\"ReminderHoursBefore\" BETWEEN 1 AND 72")
        );
        builder.Ignore(x => x.QuietHours);
        builder.Property(x => x.SmsSender).HasMaxLength(16);
        builder.Property(x => x.Version).IsConcurrencyToken();
        // One row per clinic.
        builder.HasIndex(x => x.ClinicId).IsUnique();
    }
}
