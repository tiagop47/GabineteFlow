using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

internal static class ClinicEntityConfiguration
{
    public static void Configure<T>(EntityTypeBuilder<T> builder)
        where T : ClinicEntity
    {
        builder.HasKey(x => x.Id);
        builder.HasAlternateKey(x => new { x.ClinicId, x.Id });
        builder.HasOne<Clinic>().WithMany().HasForeignKey(x => x.ClinicId).OnDelete(DeleteBehavior.Restrict);
    }
}
