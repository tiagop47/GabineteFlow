using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Infrastructure.Repositories;

/// <summary>
///     In organization mode a bookable professional is a profile of an active team member,
///     scoped to this workspace. Historical/unlinked profiles remain stored, but are not new booking choices.
/// </summary>
internal static class TeamPractitioners
{
    public static IQueryable<Practitioner> Active(ApplicationDbContext db, Guid clinic)
    {
        return db.Practitioners.Where(practitioner =>
            practitioner.ClinicId == clinic
            && practitioner.Active
            && db.PractitionerStaffLinks.Any(link =>
                link.ClinicId == clinic
                && link.PractitionerId == practitioner.Id
                && db.StaffMembers.Any(member =>
                    member.OrganizationId == link.OrganizationId
                    && member.Id == link.StaffMemberId
                    && member.Active
                )
            )
        );
    }
}
