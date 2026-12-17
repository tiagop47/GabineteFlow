using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Mappers;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class XdCustomerLinkRepositoryScopeTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>
{
    private ApplicationDbContext AppDb() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(fixture.Connection).Options);

    private static IHttpContextAccessor SessionOf(Guid organization)
    {
        var http = new DefaultHttpContext();
        http.Features.Set(
            new EstablishmentExecutionContext(
                organization,
                Guid.NewGuid(),
                "other-org-user",
                "Admin",
                new HashSet<string>()
            )
        );
        return new FixedHttpContext(http);
    }

    [PostgresFact]
    public async Task A_session_of_another_organization_neither_sees_nor_links_this_clinics_patients()
    {
        await using var db = AppDb();
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var patient = new CreatePatient($"0 Scope {Guid.NewGuid():N}").ToEntity(
            organization,
            DateTimeOffset.UtcNow
        );
        db.Patients.Add(patient);
        await db.SaveChangesAsync();
        var connection = Guid.NewGuid();
        var ownScope = new XdCustomerLinkRepository(AppDb(), TimeProvider.System, SessionOf(organization));
        var foreignScope = new XdCustomerLinkRepository(
            AppDb(),
            TimeProvider.System,
            SessionOf(Guid.NewGuid())
        );

        var visibleToOwner = await ownScope.PatientsNotInXdAsync(
            fixture.ClinicId,
            connection,
            1,
            100,
            default
        );
        var visibleToForeign = await foreignScope.PatientsNotInXdAsync(
            fixture.ClinicId,
            connection,
            1,
            100,
            default
        );
        var link = new ExternalCustomerReference(
            fixture.ClinicId,
            patient.Id,
            connection,
            91001,
            "SCOPE91001",
            DateTimeOffset.UtcNow
        );
        await Assert.ThrowsAsync<DomainException>(() =>
            foreignScope.LinkCustomerAsync(link, "actor", default)
        );

        Assert.Contains(visibleToOwner.Items, x => x.Id == patient.Id);
        Assert.Equal(0, visibleToForeign.TotalCount);
        Assert.False(await db.CustomerReferences.AnyAsync(x => x.PatientId == patient.Id));
    }

    // HttpContextAccessor keeps its context in a static AsyncLocal, so two sessions in one test would collide.
    private sealed class FixedHttpContext(HttpContext context) : IHttpContextAccessor
    {
        public HttpContext? HttpContext
        {
            get => context;
            set => throw new NotSupportedException();
        }
    }
}
