using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Admin.Core.Persistence;

public static class OrganizationSeats
{
    // Only identity metadata crosses the plane boundary, never patient or clinical data.
    public static IQueryable<string> ActiveUserIds(AdminDbContext db, Guid organizationId)
    {
        return db
            .EstablishmentAccesses.Where(x => x.OrganizationId == organizationId && x.Active)
            .Select(x => x.UserId)
            .Union(
                db.OrganizationLeaders.Where(x => x.OrganizationId == organizationId && x.Active)
                    .Select(x => x.UserId)
            )
            .Union(
                db.StaffSeats.Where(x => x.OrganizationId == organizationId && x.Active && x.UserId != null)
                    .Select(x => x.UserId!)
            );
    }
}
