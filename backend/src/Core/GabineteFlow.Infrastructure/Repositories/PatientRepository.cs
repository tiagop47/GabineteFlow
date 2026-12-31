using System.Text.RegularExpressions;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Mappers;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed partial class PatientRepository(
    ApplicationDbContext db,
    TimeProvider clock,
    AgendaAccessContext? access = null,
    ICallerContextAccessor? caller = null,
    IEstablishmentDirectory? directory = null,
    IEstablishmentAccessService? entitlements = null
) : IPatientRepository
{
    private readonly ClinicOrganizationScope scope = new(db, caller);

    private Guid? SessionOrganization => scope.SessionOrganization;

    public Task<IReadOnlyList<Guid>> AuthorizedHistoryClinicsAsync(
        Guid clinic,
        CancellationToken ct,
        bool clinical = false
    )
    {
        return ClinicRepositorySupport.AuthorizedHistoryClinicsAsync(
            clinic,
            caller,
            access,
            directory,
            entitlements,
            ct,
            clinical
        );
    }

    public Task<PagedResult<PatientView>> PatientsPageAsync(
        Guid clinic,
        string query,
        int page,
        int pageSize,
        CancellationToken ct,
        bool archived = false
    )
    {
        return ClinicRepositorySupport.PageAsync(
            MatchingPatients(
                    OrganizationPatients(clinic)
                        .AsNoTracking()
                        .Where(x =>
                            archived
                                ? !x.Active && !x.IsAnonymized && x.ArchivedUtc != null
                                : x.ArchivedUtc == null
                        ),
                    query
                )
                .OrderBy(x => x.Name)
                .ThenBy(x => x.Id)
                .Select(ClinicMappers.AsPatientView),
            page,
            pageSize,
            ct
        );
    }

    public Task<bool> HasXdReferenceAsync(Guid organizationId, Guid patientId, CancellationToken ct)
    {
        return db.CustomerReferences.AnyAsync(
            x =>
                x.PatientId == patientId
                && db.ClinicOrganizations.Any(c =>
                    c.ClinicId == x.ClinicId && c.OrganizationId == organizationId
                ),
            ct
        );
    }

    public async Task<IReadOnlyList<PatientView>> SearchPatientsAsync(
        Guid clinic,
        string query,
        int page,
        CancellationToken ct
    )
    {
        return await MatchingPatients(
                OrganizationPatients(clinic).AsNoTracking().Where(x => x.ArchivedUtc == null),
                query
            )
            .OrderBy(x => x.Name)
            .ThenBy(x => x.Id)
            .Select(ClinicMappers.AsPatientView)
            .Skip((page - 1) * 30)
            .Take(30)
            .ToListAsync(ct);
    }

    public Task<ExternalCustomerReference?> GetReferenceAsync(Guid clinic, Guid patient, CancellationToken ct)
    {
        return XdCustomerReferenceGuard.FindAsync(db, scope, clinic, patient, ct);
    }

    public async Task AddPatientAsync(
        Patient patient,
        ExternalCustomerReference? reference,
        ClinicContext context,
        CancellationToken ct
    )
    {
        var orgId = await scope.RequireOrganizationIdAsync(context.ClinicId, ct);
        if (patient.OrganizationId != orgId)
        {
            throw new NotFoundException();
        }

        await using var transaction =
            reference is not null && db.Database.CurrentTransaction is null
                ? await db.Database.BeginTransactionAsync(ct)
                : null;
        if (reference is not null)
        {
            await XdErasureLock.AcquireAsync(db, orgId, reference.ConnectionId, ct);
            if (
                await db.ErasedXdCustomers.AnyAsync(
                    x =>
                        x.OrganizationId == orgId
                        && x.ConnectionId == reference.ConnectionId
                        && x.CustomerId == reference.CustomerId,
                    ct
                )
            )
            {
                throw new ConflictException(XdCustomerReferenceGuard.ErasedXdCustomerMessage);
            }

            await XdCustomerReferenceGuard.EnsureNoCollisionAsync(db, reference, ct);
        }

        db.Patients.Add(patient);
        if (reference is not null)
        {
            db.CustomerReferences.Add(reference);
        }

        ClinicRepositorySupport.Audit(
            db,
            clock,
            context.ClinicId,
            context.ActorId,
            reference is null ? "Patient.Created" : "Patient.ImportedFromXd",
            patient.Id
        );
        await ClinicRepositorySupport.SaveAsync(db, ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }
    }

    public async Task<Patient> UpdatePatientAsync(
        ClinicContext context,
        Guid id,
        UpdatePatient request,
        CancellationToken ct
    )
    {
        var entity =
            await OrganizationPatients(context.ClinicId).SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new NotFoundException();
        if (entity.Version != request.Version)
        {
            throw new StaleVersionException();
        }

        if (request.BirthDateSpecified)
        {
            if (await HasXdReferenceAsync(entity.OrganizationId, entity.Id, ct))
            {
                throw new DomainException(
                    "A data de nascimento é fornecida pelo XD e não pode ser editada nesta ficha."
                );
            }

            if (request.BirthDate != entity.BirthDate)
            {
                DateOnly? localToday = null;
                if (request.BirthDate.HasValue)
                {
                    var timeZone = await db
                        .Clinics.AsNoTracking()
                        .Where(x => x.Id == context.ClinicId)
                        .Select(x => x.TimeZone)
                        .SingleAsync(ct);
                    var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
                    localToday = DateOnly.FromDateTime(
                        TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime
                    );
                }

                entity.ChangeBirthDate(
                    request.BirthDate,
                    localToday ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime)
                );
            }
        }

        entity.Update(request.Name, request.Email, request.Phone, request.TaxNumber);
        ClinicRepositorySupport.Audit(db, clock, context.ClinicId, context.ActorId, "Patient.Updated", id);
        await ClinicRepositorySupport.SaveAsync(db, ct);
        return entity;
    }

    public async Task<Patient> SetPatientActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Serialize archive with new bookings and anonymization across clinics.
        await AvailabilityRepository.LockPatientAsync(db, context.ClinicId, id, ct);
        var entity =
            await OrganizationPatients(context.ClinicId).SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new NotFoundException();
        if (entity.Version != request.Version)
        {
            throw new StaleVersionException();
        }

        var changed = request.Active ? entity.Reactivate() : entity.Archive(clock.GetUtcNow());
        if (changed)
        {
            ClinicRepositorySupport.Audit(
                db,
                clock,
                context.ClinicId,
                context.ActorId,
                request.Active ? "Patient.Reactivated" : "Patient.Archived",
                id
            );
            await ClinicRepositorySupport.SaveAsync(db, ct);
        }

        await transaction.CommitAsync(ct);
        return entity;
    }

    public async Task<PagedResult<PatientAppointmentHistoryItem>> PatientAppointmentHistoryAsync(
        Guid clinic,
        Guid patient,
        int page,
        int pageSize,
        CancellationToken ct
    )
    {
        if (access?.OwnAgendaOnly == true)
        {
            throw new UnauthorizedAccessException();
        }

        if (await GetPatientAsync(clinic, patient, ct) is null)
        {
            throw new NotFoundException();
        }

        var allowed = await AuthorizedHistoryClinicsAsync(clinic, ct);

        var baseQuery = db
            .Appointments.AsNoTracking()
            .Where(x =>
                x.PatientId == patient
                && allowed.Contains(x.ClinicId)
                && (SessionOrganization == null || x.OrganizationId == SessionOrganization)
            );

        var count = await baseQuery.CountAsync(ct);
        if (count == 0)
        {
            return new PagedResult<PatientAppointmentHistoryItem>([], 1, pageSize, 0);
        }

        var lastPage = Math.Max(1, (int)Math.Ceiling(count / (double)pageSize));
        page = Math.Clamp(page, 1, lastPage);

        var pagedAppointments = await (
            from a in baseQuery
                .OrderByDescending(x => x.StartsAt)
                .ThenBy(x => x.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
            join c in db.Clinics.AsNoTracking() on a.ClinicId equals c.Id
            join p in db.Patients.AsNoTracking()
                on new { a.OrganizationId, Id = a.PatientId } equals new { p.OrganizationId, p.Id }
            join pr in db.Practitioners.AsNoTracking()
                on new { a.ClinicId, Id = a.PractitionerId } equals new { pr.ClinicId, pr.Id }
            select new PatientAppointmentHistoryItem(a.ClinicId, c.Name, a.ToDto(p.Name, pr.Name))
        ).ToListAsync(ct);

        return new PagedResult<PatientAppointmentHistoryItem>(pagedAppointments, page, pageSize, count);
    }

    private IQueryable<Patient> OrganizationPatients(Guid clinic)
    {
        return scope.Patients(clinic);
    }

    private static string TaxSearch(string query)
    {
        return query.Length <= 30 ? Patient.NormalizeTaxNumber(query) ?? query : query;
    }

    public Task<Patient?> GetPatientAsync(Guid clinic, Guid id, CancellationToken ct)
    {
        return OrganizationPatients(clinic).AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
    }

    private const string PhoneNormalizationPattern = @"^\s*(?:\+\s*3\s*5\s*1|0\s*0\s*3\s*5\s*1)|[^0-9]+";

    [GeneratedRegex(@"^[0-9+().\s-]+$", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex PhoneCharsRegex();

    [GeneratedRegex(PhoneNormalizationPattern, RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex PhoneNormalizationRegex();

    private static string PhoneSearchDigits(string query)
    {
        try
        {
            return PhoneCharsRegex().IsMatch(query) ? PhoneNormalizationRegex().Replace(query, "") : "";
        }
        catch (RegexMatchTimeoutException)
        {
            return "";
        }
    }

    private static IQueryable<Patient> MatchingPatients(IQueryable<Patient> patients, string query)
    {
        if (query == "")
        {
            return patients;
        }

        var digits = PhoneSearchDigits(query);
        var taxNumber = TaxSearch(query);
        var namePattern = $"%{query}%";
        return patients.Where(x =>
            EF.Functions.ILike(
                ApplicationDbContext.Unaccent(x.Name),
                ApplicationDbContext.Unaccent(namePattern)
            )
            || (x.TaxNumber != null && x.TaxNumber.Contains(taxNumber))
            || (
                x.Phone != null
                && (
                    digits == ""
                        ? x.Phone.Contains(query)
                        : ApplicationDbContext
                            .RegexpReplace(x.Phone, PhoneNormalizationPattern, "", "g")
                            .Contains(digits)
                )
            )
        );
    }
}
