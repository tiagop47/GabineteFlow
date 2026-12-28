using System.Data;
using System.Text.Json;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

internal sealed class OnlineBookingPortalStore(
    ApplicationDbContext db,
    OnlineBookingPublicCatalogStore catalog,
    TimeProvider? clock
)
{
    private Task<(string Name, string TimeZone)> GetClinicAsync(Guid clinic, CancellationToken ct) =>
        catalog.GetClinicAsync(clinic, ct);

    public async Task<Guid> CreateUnverifiedPatientAsync(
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
        var patient = Patient.CreateOnline(organization, name, now, email, phone);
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
        return patient.Id;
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

    private static System.Linq.Expressions.Expression<
        Func<Appointment, PortalBookingRequest>
    > AsPortalBookingRequest(DateTimeOffset now) =>
        appointment => new PortalBookingRequest(
            appointment.Id,
            appointment.StartsAt,
            appointment.ServiceName,
            appointment.Practitioner.Name,
            appointment.PendingApproval
                ? appointment.ProposalStatus == AppointmentProposalStatus.Proposed
                    ? appointment.ProposalExpiresAt > now && appointment.ProposedStartsAt > now
                        ? PortalBookingStatus.Proposed
                        : PortalBookingStatus.Expired
                    : appointment.OnlineRequestExpiresAt > now
                        ? PortalBookingStatus.Pending
                        : PortalBookingStatus.Cancelled
                : appointment.Status == AppointmentStatus.Cancelled
                    ? appointment.ProposalStatus == AppointmentProposalStatus.Expired
                        ? PortalBookingStatus.Expired
                        : PortalBookingStatus.Cancelled
                    : appointment.Status == AppointmentStatus.Completed
                        ? PortalBookingStatus.Completed
                        : appointment.Status == AppointmentStatus.NoShow
                            ? PortalBookingStatus.NoShow
                            : PortalBookingStatus.Accepted,
            appointment.EndsAt,
            appointment.ServiceId,
            appointment.PractitionerId,
            appointment.PendingApproval
            && appointment.ProposalStatus == AppointmentProposalStatus.Proposed
            && (appointment.ProposalExpiresAt <= now || appointment.ProposedStartsAt <= now)
                ? AppointmentProposalStatus.Expired
                : appointment.ProposalStatus,
            appointment.ProposalVersion,
            appointment.ProposedStartsAt,
            appointment.ProposedEndsAt,
            appointment.ProposalExpiresAt
        );

    internal async Task<PortalBookingRequest> ProjectPortalRequestAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        DateTimeOffset now,
        CancellationToken ct
    ) =>
        await db
            .Appointments.AsNoTracking()
            .Where(appointment =>
                appointment.ClinicId == target.ClinicId
                && appointment.OrganizationId == target.OrganizationId
                && appointment.Id == appointmentId
                && appointment.Origin == "Online"
                && appointment.PortalRequestOwnerId == ownerId
                && !appointment.Patient.IsAnonymized
            )
            .Select(AsPortalBookingRequest(now))
            .SingleOrDefaultAsync(ct)
        ?? throw new NotFoundException();

    public async Task<PortalBookingRequests> ListPortalRequestsAsync(
        PublicBookingTarget target,
        string ownerId,
        int page,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        const int pageSize = 30;
        var (_, timeZone) = await GetClinicAsync(target.ClinicId, ct);
        var preIntakeEnabled = await db
            .OnlineBookingSettings.AsNoTracking()
            .Where(s => s.ClinicId == target.ClinicId)
            .Select(s => s.PreIntakeEnabled)
            .SingleOrDefaultAsync(ct);
        var items = await db
            .Appointments.AsNoTracking()
            .Where(appointment =>
                appointment.ClinicId == target.ClinicId
                && appointment.OrganizationId == target.OrganizationId
                && appointment.Origin == "Online"
                && appointment.PortalRequestOwnerId == ownerId
                && !appointment.Patient.IsAnonymized
            )
            .OrderByDescending(appointment =>
                appointment.PendingApproval
                && appointment.ProposalStatus == AppointmentProposalStatus.Proposed
                && appointment.ProposalExpiresAt > now
                && appointment.ProposedStartsAt != null
                    ? appointment.ProposedStartsAt.Value
                    : appointment.StartsAt
            )
            .ThenByDescending(appointment => appointment.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize + 1)
            .Select(AsPortalBookingRequest(now))
            .ToListAsync(ct);

        var preIntakeStatuses = await PreIntakeStatusesAsync(
            target.ClinicId,
            items.Select(x => x.Id).ToArray(),
            ct
        );
        items = items
            .Select(x => x with { PreIntakeStatus = preIntakeStatuses.GetValueOrDefault(x.Id) })
            .ToList();

        return new(timeZone, items.Take(pageSize).ToArray(), items.Count > pageSize, preIntakeEnabled);
    }

    public async Task<IReadOnlyList<PortalSessionPackView>> ListPortalPacksAsync(
        PublicBookingTarget target,
        string ownerId,
        string verifiedEmail,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        // The portal owner reaches a patient only through the requests it submitted AND the mailbox
        // proven by the redeemed link: staff approval can reassign the appointment to another patient
        // record, so that record must still carry the same verified email. Contact data never links.
        var patientIds = await db
            .Appointments.AsNoTracking()
            .Where(appointment =>
                appointment.ClinicId == target.ClinicId
                && appointment.OrganizationId == target.OrganizationId
                && appointment.Origin == "Online"
                && appointment.PortalRequestOwnerId == ownerId
                && appointment.Patient.OrganizationId == target.OrganizationId
                && appointment.Patient.Active
                && !appointment.Patient.IsAnonymized
                && appointment.Patient.Email != null
                && appointment.Patient.Email.Trim().ToLower() == verifiedEmail
            )
            .Select(appointment => appointment.PatientId)
            .Distinct()
            .ToListAsync(ct);
        if (patientIds.Count == 0)
            return [];

        var packs = await db
            .PatientSessionPacks.AsNoTracking()
            .Where(pack =>
                pack.ClinicId == target.ClinicId
                && patientIds.Contains(pack.PatientId)
                && pack.VoidedAtUtc == null
                && pack.RemainingSessions > 0
                && (pack.ExpiresAtUtc == null || pack.ExpiresAtUtc > now)
            )
            // Soonest expiry first, packs without expiry last; ties by name for a stable order.
            .OrderBy(pack => pack.ExpiresAtUtc == null)
            .ThenBy(pack => pack.ExpiresAtUtc)
            .ThenBy(pack => pack.Name)
            .ThenBy(pack => pack.Id)
            .Select(pack => new
            {
                pack.Id,
                pack.Name,
                pack.ServiceId,
                pack.GrantedSessions,
                pack.RemainingSessions,
                pack.ExpiresAtUtc,
            })
            .ToListAsync(ct);

        var serviceIds = packs
            .Where(pack => pack.ServiceId.HasValue)
            .Select(pack => pack.ServiceId!.Value)
            .Distinct()
            .ToList();
        var serviceNames =
            serviceIds.Count == 0
                ? new Dictionary<Guid, string>()
                : await db
                    .Services.AsNoTracking()
                    .Where(service => service.ClinicId == target.ClinicId && serviceIds.Contains(service.Id))
                    .ToDictionaryAsync(service => service.Id, service => service.Name, ct);

        var expiringBefore = now.AddDays(14);
        return packs
            .Select(pack => new PortalSessionPackView(
                pack.Id,
                pack.Name,
                pack.ServiceId,
                pack.ServiceId is { } service ? serviceNames.GetValueOrDefault(service) : null,
                pack.GrantedSessions,
                pack.RemainingSessions,
                pack.ExpiresAtUtc,
                pack.ExpiresAtUtc is { } expires && expires <= expiringBefore
            ))
            .ToList();
    }

    private async Task<Dictionary<Guid, PortalPreIntakeStatus>> PreIntakeStatusesAsync(
        Guid clinicId,
        Guid[] appointmentIds,
        CancellationToken ct
    )
    {
        if (appointmentIds.Length == 0)
            return [];
        var rows = await db
            .AppointmentPreIntakes.AsNoTracking()
            .Where(x => x.ClinicId == clinicId && appointmentIds.Contains(x.AppointmentId))
            .Select(x => new { x.AppointmentId, x.Status })
            .ToListAsync(ct);
        return rows.ToDictionary(
            x => x.AppointmentId,
            x =>
                x.Status == PreIntakeStatus.Submitted ? PortalPreIntakeStatus.Submitted
                : x.Status == PreIntakeStatus.Revoked ? PortalPreIntakeStatus.Revoked
                : PortalPreIntakeStatus.None
        );
    }

    public Task<PortalOwnContact?> GetPortalOwnContactAsync(
        PublicBookingTarget target,
        string ownerId,
        CancellationToken ct
    )
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        return db
            .Appointments.AsNoTracking()
            .Where(appointment =>
                appointment.ClinicId == target.ClinicId
                && appointment.OrganizationId == target.OrganizationId
                && appointment.Origin == "Online"
                && appointment.PortalRequestOwnerId == ownerId
                // Only an unexpired unverified request; an approval may have switched the patient.
                && appointment.PendingApproval
                && (
                    appointment.ProposalStatus == AppointmentProposalStatus.Proposed
                        ? appointment.ProposalExpiresAt > now
                        : appointment.OnlineRequestExpiresAt > now
                )
                && appointment.Patient.OrganizationId == target.OrganizationId
                && appointment.Patient.Active
                && !appointment.Patient.IsAnonymized
            )
            .OrderByDescending(appointment => appointment.OnlineRequestExpiresAt)
            .ThenByDescending(appointment => appointment.StartsAt)
            .ThenByDescending(appointment => appointment.Id)
            .Select(appointment => new PortalOwnContact(appointment.Patient.Name, appointment.Patient.Phone))
            .FirstOrDefaultAsync(ct);
    }
}
