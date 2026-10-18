using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class ExternalCustomerReferenceConfiguration
    : IEntityTypeConfiguration<ExternalCustomerReference>
{
    public void Configure(EntityTypeBuilder<ExternalCustomerReference> builder)
    {
        ClinicEntityConfiguration.Configure(builder);
        builder.Property(x => x.CustomerKey).HasMaxLength(50);
        OrganizationPatientConfiguration.Configure(builder);
        builder
            .HasIndex(x => new
            {
                x.ClinicId,
                x.ConnectionId,
                x.CustomerId,
            })
            .IsUnique();
        builder
            .HasIndex(x => new
            {
                x.ClinicId,
                x.ConnectionId,
                x.CustomerKey,
            })
            .IsUnique();
        builder.HasIndex(x => new { x.ClinicId, x.PatientId }).IsUnique();
    }
}
