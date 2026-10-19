using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Admin.Core.Persistence;

public static class OrganizationSeats
{
    // Only identity metadata crosses the plane boundary, never patient or clinical data.
    public static IQueryable<string> ActiveUserIds(AdminDbContext db, Guid organizationId) =>
        db.Database.SqlQuery<string>(
            $"""
            SELECT "UserId" AS "Value" FROM admin.establishment_accesses WHERE "OrganizationId" = {organizationId} AND "Active"
            UNION SELECT "UserId" AS "Value" FROM admin.organization_leaders WHERE "OrganizationId" = {organizationId} AND "Active"
            UNION SELECT "UserId" AS "Value" FROM public."StaffMembers" WHERE "OrganizationId" = {organizationId} AND "Active"
            """
        );
}
