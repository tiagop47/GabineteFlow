using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class PaginationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Pages_are_bounded_stable_searchable_and_isolated_by_clinic()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var clinic = Guid.NewGuid();
        var otherClinic = Guid.NewGuid();
        db.Clinics.AddRange(new Clinic(clinic, "Pagination test"), new Clinic(otherClinic, "Other clinic"));
        db.ClinicOrganizations.AddRange(
            new ClinicOrganization(clinic, clinic),
            new ClinicOrganization(otherClinic, otherClinic)
        );
        var prefix = "Page-" + Guid.NewGuid().ToString("N");
        foreach (var owner in new[] { clinic, otherClinic })
            for (var i = 0; i < 23; i++)
            {
                // Identical names exercise the stable ID tie-breaker across pages.
                db.Patients.Add(new Patient(owner, prefix, DateTimeOffset.UtcNow));
                db.Services.Add(new Service(owner, prefix, 30, 20));
                db.Practitioners.Add(new Practitioner(owner, prefix));
            }
        await db.SaveChangesAsync();
        var store = new ClinicRepository(db, TimeProvider.System);
        var patients = await store.PatientsPageAsync(clinic, prefix.ToUpperInvariant(), 1, 10, default);
        var nextPatients = await store.PatientsPageAsync(clinic, prefix, 2, 10, default);
        var lastPatients = await store.PatientsPageAsync(clinic, prefix, 999, 10, default);
        Assert.Equal(23, patients.TotalCount);
        Assert.Equal(3, patients.TotalPages);
        Assert.Equal(10, patients.Items.Count);
        Assert.Empty(patients.Items.Select(x => x.Id).Intersect(nextPatients.Items.Select(x => x.Id)));
        Assert.All(patients.Items.Concat(nextPatients.Items), x => Assert.Equal(clinic, x.OrganizationId));
        Assert.Equal(3, lastPatients.Page);
        Assert.Equal(3, lastPatients.Items.Count);
        var repeated = await store.PatientsPageAsync(clinic, prefix, 1, 10, default);
        Assert.Equal(patients.Items.Select(x => x.Id), repeated.Items.Select(x => x.Id));
        var services = await store.ServicesPageAsync(clinic, prefix, 2, 10, null, default);
        var practitioners = await store.PractitionersPageAsync(clinic, prefix, 3, 10, default);
        Assert.Equal(23, services.TotalCount);
        Assert.Equal(10, services.Items.Count);
        Assert.All(services.Items, x => Assert.Equal(clinic, x.ClinicId));
        Assert.Equal(23, practitioners.TotalCount);
        Assert.Equal(3, practitioners.Items.Count);
        Assert.All(practitioners.Items, x => Assert.Equal(clinic, x.ClinicId));
        var empty = await store.ServicesPageAsync(clinic, prefix + "-absent", 5, 10, null, default);
        Assert.Empty(empty.Items);
        Assert.Equal(0, empty.TotalCount);
        Assert.Equal(1, empty.Page);
        Assert.Equal(1, empty.TotalPages);
    }
}
