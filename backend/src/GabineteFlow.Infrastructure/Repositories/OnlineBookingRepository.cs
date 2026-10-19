using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class OnlineBookingRepository(ApplicationDbContext db, IConfiguration? configuration = null) : IOnlineBookingRepository
{
    public async Task<PublicBookingTarget?> FindEnabledBySlugAsync(string slug, CancellationToken ct) =>
        await (
            from settings in db.OnlineBookingSettings.AsNoTracking()
            join owner in db.ClinicOrganizations.AsNoTracking() on settings.ClinicId equals owner.ClinicId
            where settings.Slug == slug && settings.Enabled
            select new PublicBookingTarget(settings.ClinicId, owner.OrganizationId)
        ).SingleOrDefaultAsync(ct);

    public Task<OnlineBookingSettings?> GetSettingsAsync(Guid clinic, CancellationToken ct) =>
        db.OnlineBookingSettings.SingleOrDefaultAsync(x => x.ClinicId == clinic, ct);

    public async Task SaveSettingsAsync(
        OnlineBookingSettings settings,
        bool isNew,
        ClinicContext context,
        CancellationToken ct
    )
    {
        if (isNew)
            db.OnlineBookingSettings.Add(settings);
        db.AuditEntries.Add(
            new(
                context.ClinicId,
                context.ActorId,
                "OnlineBooking.SettingsUpdated",
                context.ClinicId,
                DateTimeOffset.UtcNow
            )
        );
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new ConflictException(
                "Esse endereço já está a ser usado por outro gabinete. Escolha outro."
            );
        }
    }

    public async Task<(string Name, string TimeZone)> GetClinicAsync(Guid clinic, CancellationToken ct)
    {
        var row =
            await db
                .Clinics.AsNoTracking()
                .Where(x => x.Id == clinic)
                .Select(x => new { x.Name, x.TimeZone })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        return (row.Name, row.TimeZone);
    }

    public async Task<IReadOnlyList<PublicService>> ListServicesAsync(
        Guid clinic,
        IReadOnlyList<Guid> ids,
        CancellationToken ct
    ) =>
        await db
            .Services.AsNoTracking()
            .Where(x => x.ClinicId == clinic && x.Active && ids.Contains(x.Id))
            .OrderBy(x => x.Name)
            .Select(x => new PublicService(x.Id, x.Name, x.DurationMinutes))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<PublicPractitioner>> ListBookablePractitionersAsync(
        Guid clinic,
        CancellationToken ct
    ) =>
        await (
            from practitioner in (configuration?.GetValue<bool>("Tenancy:Enabled") == true
                ? TeamPractitioners.Active(db, clinic) : db.Practitioners).AsNoTracking()
            where
                practitioner.ClinicId == clinic
                && practitioner.Active
                && db.PractitionerAvailability.Any(a =>
                    a.ClinicId == clinic
                    && a.PractitionerId == practitioner.Id
                    && a.Enforced && a.WindowsJson != "[]"
                )
                && !db.PractitionerStaffLinks.Any(link =>
                    link.ClinicId == clinic
                    && link.PractitionerId == practitioner.Id
                    && db.StaffMembers.Any(staff =>
                        staff.OrganizationId == link.OrganizationId
                        && staff.Id == link.StaffMemberId
                        && !staff.Active
                    )
                )
            orderby practitioner.Name, practitioner.Id
            select new PublicPractitioner(practitioner.Id, practitioner.Name)
        ).ToListAsync(ct);

    public async Task<(Guid Id, bool Created)> FindOrCreatePatientAsync(
        Guid clinic,
        string name,
        string phone,
        string? email,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == clinic)
            .Select(x => x.OrganizationId)
            .SingleAsync(ct);
        var normalized = name.ToLower();
        var existing = await db
            .Patients.AsNoTracking()
            .Where(x =>
                x.OrganizationId == organization
                && x.Active
                && x.Phone == phone
                && x.Name.ToLower() == normalized
            )
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(ct);
        if (existing is { } id)
            return (id, false);
        var patient = new Patient(organization, name, now, email, phone);
        db.Patients.Add(patient);
        db.AuditEntries.Add(
            new(
                clinic,
                Application.Services.OnlineBookingService.Actor,
                "Patient.CreatedOnline",
                patient.Id,
                now
            )
        );
        await db.SaveChangesAsync(ct);
        return (patient.Id, true);
    }

    public async Task DeactivatePatientAsync(Guid patient, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var entity = await db.Patients.SingleOrDefaultAsync(x => x.Id == patient, ct);
        if (entity is null || !entity.Active)
            return;
        entity.Deactivate();
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<PendingOnlineRequest>> ListPendingAsync(
        Guid clinic,
        DateTimeOffset now,
        CancellationToken ct
    ) =>
        await (
            from appointment in db.Appointments.AsNoTracking()
            join patient in db.Patients.AsNoTracking()
                on new { appointment.OrganizationId, Id = appointment.PatientId } equals new
                {
                    patient.OrganizationId,
                    patient.Id,
                }
            join practitioner in db.Practitioners.AsNoTracking()
                on new { appointment.ClinicId, Id = appointment.PractitionerId } equals new
                {
                    practitioner.ClinicId,
                    practitioner.Id,
                }
            where
                appointment.ClinicId == clinic
                && appointment.PendingApproval
                && appointment.Status == AppointmentStatus.Scheduled
                && appointment.EndsAt > now
                && appointment.StartsAt > now.AddMinutes(-GabineteFlow.Domain.Rules.MaxDurationMinutes)
            orderby appointment.StartsAt
            select new PendingOnlineRequest(
                appointment.Id,
                appointment.Version,
                appointment.StartsAt,
                appointment.EndsAt,
                patient.Id,
                patient.Name,
                patient.Phone,
                patient.Email,
                appointment.ServiceName,
                practitioner.Name
            )
        )
            .Take(200)
            .ToListAsync(ct);

    public Task<int> CountPendingByPhoneAsync(
        Guid clinic,
        string phone,
        DateTimeOffset now,
        CancellationToken ct
    ) =>
        (
            from appointment in db.Appointments.AsNoTracking()
            join patient in db.Patients.AsNoTracking()
                on new { appointment.OrganizationId, Id = appointment.PatientId } equals new
                {
                    patient.OrganizationId,
                    patient.Id,
                }
            where
                appointment.ClinicId == clinic
                && appointment.PendingApproval
                && appointment.Status == AppointmentStatus.Scheduled
                && appointment.EndsAt > now
                && patient.Phone == phone
                && appointment.StartsAt > now.AddMinutes(-GabineteFlow.Domain.Rules.MaxDurationMinutes)
            select appointment.Id
        ).CountAsync(ct);
}
