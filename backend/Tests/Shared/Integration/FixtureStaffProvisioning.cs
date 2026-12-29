using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Tests.Integration;

internal static class FixtureStaffProvisioning
{
    public static async Task<Guid> PractitionerAsync(
        PostgresFixture fixture,
        string name,
        Guid? clinic = null
    )
    {
        return (await PractitionerAccountAsync(fixture, name, clinic)).PractitionerId;
    }

    public static async Task<(
        Guid PractitionerId,
        string Username,
        Guid StaffMemberId
    )> PractitionerAccountAsync(PostgresFixture fixture, string name, Guid? clinic = null)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var clinicId = clinic ?? fixture.ClinicId;
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == clinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var username = "fixture-" + Guid.NewGuid().ToString("N");
        var user = new AppUser { UserName = username, ClinicId = clinicId };
        var created = await users.CreateAsync(user, fixture.Password);
        Assert.True(created.Succeeded);
        Assert.True((await users.AddToRoleAsync(user, "Practitioner")).Succeeded);
        var staff = new StaffMember(organization, user.Id, name);
        var practitioner = new Practitioner(clinicId, name);
        db.StaffMembers.Add(staff);
        db.Practitioners.Add(practitioner);
        db.PractitionerStaffLinks.Add(
            new PractitionerStaffLink(clinicId, practitioner.Id, organization, staff.Id)
        );
        await db.SaveChangesAsync();
        return (practitioner.Id, username, staff.Id);
    }
}
