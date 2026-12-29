using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure;

// Shared by session capabilities and request authorization so an inactive profile
// cannot advertise permissions that the same request would subsequently reject.
public sealed class ActiveStaffProfileResolver(ApplicationDbContext db) : IActiveStaffProfileResolver
{
    public Task<ActiveStaffProfile?> ResolveAsync(
        string userId,
        Guid clinicId,
        Guid? organizationId,
        CancellationToken ct
    )
    {
        return (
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
}
