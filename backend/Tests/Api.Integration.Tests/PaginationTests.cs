using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class PaginationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Both_patient_searches_match_phone_digits_independently_of_format()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var clinic = Guid.NewGuid();
        db.Clinics.Add(new Clinic(clinic, "Phone search"));
        db.ClinicOrganizations.Add(new ClinicOrganization(clinic, clinic));
        var now = DateTimeOffset.UtcNow;
        var international = new Patient(clinic, "International format", now, phone: "+351912345678");
        var spaced = new Patient(clinic, "National format", now, phone: "912 345 678");
        var internationalSpaced = new Patient(
            clinic,
            "International spaced",
            now,
            phone: "00351 912-345-678"
        );
        db.Patients.AddRange(
            international,
            spaced,
            internationalSpaced,
            new Patient(clinic, "Different patient", now, phone: "+351912345679")
        );
        await db.SaveChangesAsync();
        var store = new ClinicRepository(db, TimeProvider.System);
        Guid[] expected = [international.Id, internationalSpaced.Id, spaced.Id];

        foreach (var query in new[] { "912345678", "+351 912 345 678", "00351912345678", "345 678" })
        {
            var search = await store.SearchPatientsAsync(clinic, query, 1, default);
            Assert.Equal(expected, search.Select(x => x.Id));
            var page = await store.PatientsPageAsync(clinic, query, 1, 10, default);
            Assert.Equal(expected, page.Items.Select(x => x.Id));
        }

        Assert.Empty(await store.SearchPatientsAsync(clinic, "51912", 1, default));
    }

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
        {
            for (var i = 0; i < 23; i++)
            {
                // Identical names exercise the stable ID tie-breaker across pages.
                db.Patients.Add(new Patient(owner, prefix, DateTimeOffset.UtcNow));
                db.Services.Add(new Service(owner, prefix, 30, 20));
                db.Practitioners.Add(new Practitioner(owner, prefix));
            }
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
