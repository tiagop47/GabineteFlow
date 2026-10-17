using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class ServiceConfiguration : IEntityTypeConfiguration<Service>
{
    public void Configure(EntityTypeBuilder<Service> builder)
    {
        ClinicEntityConfiguration.Configure(builder);
        builder.Property(x => x.Name).HasMaxLength(100);
        builder.Property(x => x.Price).HasPrecision(8, 2);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("service_duration", "\"DurationMinutes\" BETWEEN 5 AND 480");
            t.HasCheckConstraint("service_price", "\"Price\" >= 0");
        });
    }
}
