using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class MessageTemplateConfiguration : IEntityTypeConfiguration<MessageTemplate>
{
    public void Configure(EntityTypeBuilder<MessageTemplate> builder)
    {
        ClinicEntityConfiguration.Configure(builder);
        builder.ToTable(
            "MessageTemplates",
            t => t.HasCheckConstraint("message_template_channel", "\"Channel\" IN ('sms','email')")
        );
        builder.Property(x => x.Name).HasMaxLength(100);
        builder.Property(x => x.Channel).HasMaxLength(10);
        builder.Property(x => x.Subject).HasMaxLength(150);
        builder.Property(x => x.Body).HasMaxLength(5000);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder.HasIndex(x => new { x.ClinicId, x.Name });
    }
}
