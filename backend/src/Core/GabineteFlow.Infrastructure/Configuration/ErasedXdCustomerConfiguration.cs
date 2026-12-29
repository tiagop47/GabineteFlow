using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class ErasedXdCustomerConfiguration : IEntityTypeConfiguration<ErasedXdCustomer>
{
    public void Configure(EntityTypeBuilder<ErasedXdCustomer> builder)
    {
        builder.HasKey(x => new
        {
            x.OrganizationId,
            x.ConnectionId,
            x.CustomerId,
        });
    }
}
