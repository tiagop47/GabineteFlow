using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

/// <summary>
/// Single place that restricts queries to the organization of the current session (when there is one),
/// shared by the clinic and XD link repositories so both apply the same tenant filter.
/// </summary>
internal sealed class ClinicOrganizationScope(ApplicationDbContext db, IHttpContextAccessor? http)
{
    public Guid? SessionOrganization =>
        http?.HttpContext?.Features.Get<EstablishmentExecutionContext>()?.OrganizationId;

    public IQueryable<Guid> Organizations(Guid clinic)
    {
        var authorizedOrganization = SessionOrganization;
        return db
            .ClinicOrganizations.Where(c =>
                c.ClinicId == clinic
                && (authorizedOrganization == null || c.OrganizationId == authorizedOrganization)
            )
            .Select(c => c.OrganizationId);
    }

    public async Task<Guid> RequireOrganizationIdAsync(Guid clinic, CancellationToken ct) =>
        await Organizations(clinic).Select(x => (Guid?)x).SingleOrDefaultAsync(ct)
        ?? throw new DomainException("O gabinete não tem organização operacional definida.");

    public IQueryable<Patient> Patients(Guid clinic) =>
        db.Patients.Where(p => Organizations(clinic).Contains(p.OrganizationId));

    public Task<ExternalCustomerReference?> FindReferenceAsync(
        Guid clinic,
        Guid patient,
        CancellationToken ct
    ) =>
        db
            .CustomerReferences.AsNoTracking()
            .SingleOrDefaultAsync(
                x =>
                    x.ClinicId == clinic
                    && x.PatientId == patient
                    && Organizations(clinic).Contains(EF.Property<Guid>(x, "OrganizationId")),
                ct
            );
}
