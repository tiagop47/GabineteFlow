using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure;

public sealed record ActiveStaffProfile(Guid StaffMemberId, Guid PractitionerId, string[] Permissions)
{
    public bool Has(string permission) => Permissions.Contains(permission, StringComparer.Ordinal);
}

// Shared by session capabilities and request authorization so an inactive profile
// cannot advertise permissions that the same request would subsequently reject.
public sealed class ActiveStaffProfileResolver(ApplicationDbContext db)
{
    public Task<ActiveStaffProfile?> ResolveAsync(
        string userId,
        Guid clinicId,
        Guid? organizationId,
        CancellationToken ct
    ) =>
        (
            from link in db.PractitionerStaffLinks.AsNoTracking()
            join staff in db.StaffMembers
                on new { link.OrganizationId, Id = link.StaffMemberId } equals new
                {
                    staff.OrganizationId,
                    staff.Id,
                }
            join practitioner in db.Practitioners
                on new { link.ClinicId, Id = link.PractitionerId } equals new
                {
                    practitioner.ClinicId,
                    practitioner.Id,
                }
            where
                link.ClinicId == clinicId
                && staff.UserId == userId
                && staff.Active
                && practitioner.Active
                && (!organizationId.HasValue || link.OrganizationId == organizationId)
            select new ActiveStaffProfile(staff.Id, link.PractitionerId, staff.Permissions)
        ).SingleOrDefaultAsync(ct);
}
