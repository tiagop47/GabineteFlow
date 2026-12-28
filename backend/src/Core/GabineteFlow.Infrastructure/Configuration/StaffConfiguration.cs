using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class StaffMemberConfiguration : IEntityTypeConfiguration<StaffMember>
{
    public void Configure(EntityTypeBuilder<StaffMember> builder)
    {
        builder.ToTable("StaffMembers");
        builder.HasKey(x => x.Id);
        builder.HasAlternateKey(x => new { x.OrganizationId, x.Id });
        builder.HasIndex(x => new { x.OrganizationId, x.UserId }).IsUnique();
        builder.HasIndex(x => new { x.UserId, x.Active });
        builder.Property(x => x.UserId).HasMaxLength(450);
        builder.Property(x => x.Name).HasMaxLength(100);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder.Property(x => x.Permissions).HasColumnType("text[]").HasDefaultValueSql("'{}'::text[]");
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t =>
            t.HasCheckConstraint("staff_transfer_buffer", "\"TransferBufferMinutes\" BETWEEN 0 AND 180")
        );
    }
}

public sealed class PractitionerStaffLinkConfiguration : IEntityTypeConfiguration<PractitionerStaffLink>
{
    public void Configure(EntityTypeBuilder<PractitionerStaffLink> builder)
    {
        builder.ToTable("PractitionerStaffLinks");
        builder.HasKey(x => new { x.ClinicId, x.PractitionerId });
        builder
            .HasOne<ClinicOrganization>()
            .WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.ClinicId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.ClinicId })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ClinicId, x.StaffMemberId }).IsUnique();
        builder
            .HasOne<Practitioner>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.PractitionerId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder
            .HasOne<StaffMember>()
            .WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.StaffMemberId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}
