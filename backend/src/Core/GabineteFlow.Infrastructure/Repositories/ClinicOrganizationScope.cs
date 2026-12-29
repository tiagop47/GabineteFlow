using GabineteFlow.Application.Abstractions;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

/// <summary>
///     Single place that restricts queries to the organization of the current session (when there is one),
///     shared by the clinic and XD link repositories so both apply the same tenant filter.
/// </summary>
internal sealed class ClinicOrganizationScope(ApplicationDbContext db, ICallerContextAccessor? caller)
{
    public Guid? SessionOrganization => caller?.CurrentTenant?.OrganizationId;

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

    public async Task<Guid> RequireOrganizationIdAsync(Guid clinic, CancellationToken ct)
    {
        return await Organizations(clinic).Select(x => (Guid?)x).SingleOrDefaultAsync(ct)
            ?? throw new DomainException("O gabinete não tem organização operacional definida.");
    }

    public IQueryable<Patient> Patients(Guid clinic)
    {
        return db.Patients.Where(p => Organizations(clinic).Contains(p.OrganizationId));
    }
}
