using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Admin.Core.Persistence;

// The clinic tables share the database with the admin schema. The Admin maps only the columns it needs,
// outside its migrations (the application owns these tables), so its queries stay in LINQ.
// Only identity metadata and counts cross this boundary, never patient or clinical data.

/// <summary>A sign-in account (<c>AspNetUsers</c>). The Admin creates leaders and resets passwords.</summary>
public sealed class PlatformAccount : IdentityUser
{
    public Guid ClinicId { get; set; }
}

public sealed class PlatformAccountClaim : IdentityUserClaim<string>;

public sealed class ClinicOwnership
{
    public Guid ClinicId { get; private set; }
    public Guid OrganizationId { get; private set; }

    private ClinicOwnership() { }

    public ClinicOwnership(Guid clinicId, Guid organizationId)
    {
        ClinicId = clinicId;
        OrganizationId = organizationId;
    }
}

public sealed class StaffSeat
{
    public Guid Id { get; private set; }
    public Guid OrganizationId { get; private set; }
    public string? UserId { get; private set; }
    public bool Active { get; private set; }
}

public sealed class AppointmentActivity
{
    public Guid Id { get; private set; }
    public Guid OrganizationId { get; private set; }
    public DateTimeOffset StartsAt { get; private set; }
}

public sealed class PatientActivity
{
    public Guid Id { get; private set; }
    public Guid OrganizationId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
}

public sealed class CashActivity
{
    public Guid Id { get; private set; }
    public Guid OrganizationId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
}

public sealed class MessageActivity
{
    /// <summary>Delivered (2) and Accepted (4) in the communications outbox.</summary>
    public static readonly int[] SentStatuses = [2, 4];

    public Guid Id { get; private set; }
    public Guid OrganizationId { get; private set; }
    public string Channel { get; private set; } = "";
    public int Status { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? AcceptedAt { get; private set; }
    public DateTimeOffset? DeliveredAt { get; private set; }
}

public sealed class AuditActivity
{
    public Guid Id { get; private set; }
    public Guid ClinicId { get; private set; }
    public DateTimeOffset At { get; private set; }
    public ClinicOwnership Clinic { get; private set; } = null!;
}

internal static class OperationalReadModels
{
    public static void Map(ModelBuilder model)
    {
        model.Entity<PlatformAccount>(b =>
        {
            b.ToTable("AspNetUsers", "public", t => t.ExcludeFromMigrations());
            b.HasKey(x => x.Id);
        });
        model.Entity<PlatformAccountClaim>(b =>
        {
            b.ToTable("AspNetUserClaims", "public", t => t.ExcludeFromMigrations());
            b.HasKey(x => x.Id);
            // Known to EF so that a new account is inserted before its claims.
            b.HasOne<PlatformAccount>().WithMany().HasForeignKey(x => x.UserId);
        });
        model.Entity<ClinicOwnership>(b =>
        {
            b.ToTable("ClinicOrganizations", "public", t => t.ExcludeFromMigrations());
            b.HasKey(x => x.ClinicId);
            // Known to EF so that a new clinic is inserted before its ownership.
            b.HasOne<OperationalClinic>().WithOne().HasForeignKey<ClinicOwnership>(x => x.ClinicId);
        });
        model.Entity<StaffSeat>(b =>
        {
            b.ToTable("StaffMembers", "public", t => t.ExcludeFromMigrations());
            b.HasKey(x => x.Id);
        });
        model.Entity<AppointmentActivity>(b =>
        {
            b.ToTable("Appointments", "public", t => t.ExcludeFromMigrations());
            b.HasKey(x => x.Id);
        });
        model.Entity<PatientActivity>(b =>
        {
            b.ToTable("Patients", "public", t => t.ExcludeFromMigrations());
            b.HasKey(x => x.Id);
        });
        model.Entity<CashActivity>(b =>
        {
            b.ToTable("CashMovements", "public", t => t.ExcludeFromMigrations());
            b.HasKey(x => x.Id);
        });
        model.Entity<MessageActivity>(b =>
        {
            b.ToTable("outbox_messages", "communications", t => t.ExcludeFromMigrations());
            b.HasKey(x => x.Id);
        });
        model.Entity<AuditActivity>(b =>
        {
            b.ToTable("AuditEntries", "public", t => t.ExcludeFromMigrations());
            b.HasKey(x => x.Id);
            b.HasOne(x => x.Clinic).WithMany().HasForeignKey(x => x.ClinicId);
        });
    }
}
