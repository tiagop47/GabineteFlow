using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class TodayQueries(
    ApplicationDbContext db,
    TimeProvider clock,
    ICallerContextAccessor? caller = null
) : ITodayQueries
{
    private readonly ClinicOrganizationScope scope = new(db, caller);

    public Task<int> CountPendingOnlineRequestsAsync(Guid clinicId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return db
            .Appointments.AsNoTracking()
            .CountAsync(
                appointment =>
                    appointment.ClinicId == clinicId
                    && (
                        scope.SessionOrganization == null
                        || appointment.OrganizationId == scope.SessionOrganization
                    )
                    && appointment.Patient.OrganizationId == appointment.OrganizationId
                    && appointment.Practitioner.ClinicId == appointment.ClinicId
                    && appointment.PendingApproval
                    && appointment.Status == AppointmentStatus.Scheduled
                    && (
                        appointment.ProposalStatus == AppointmentProposalStatus.Proposed
                            ? appointment.ProposalExpiresAt > now && appointment.ProposedEndsAt > now
                            : appointment.OnlineRequestExpiresAt > now
                                && appointment.EndsAt > now
                                && appointment.StartsAt > now.AddMinutes(-Rules.MaxDurationMinutes)
                    ),
                ct
            );
    }

    public Task<int> CountXdContactIssuesAsync(Guid clinicId, CancellationToken ct)
    {
        return db
            .XdContactStates.AsNoTracking()
            .CountAsync(x => x.ClinicId == clinicId && x.Issue != XdContactIssue.None, ct);
    }

    public async Task<TodayExpiringPacks> GetExpiringPacksAsync(
        Guid clinicId,
        DateTimeOffset nowUtc,
        DateTimeOffset windowEndUtc,
        CancellationToken ct
    )
    {
        var organizations = scope.Organizations(clinicId);
        var eligible = db
            .PatientSessionPacks.AsNoTracking()
            .Where(pack =>
                pack.ClinicId == clinicId
                && pack.VoidedAtUtc == null
                && pack.RemainingSessions > 0
                && pack.ExpiresAtUtc != null
                && pack.ExpiresAtUtc > nowUtc
                && pack.ExpiresAtUtc <= windowEndUtc
            )
            .Join(
                db.Patients.AsNoTracking().Where(patient => patient.Active && !patient.IsAnonymized),
                pack => pack.PatientId,
                patient => patient.Id,
                (pack, patient) => new { pack, patient }
            )
            .Where(x => organizations.Contains(x.patient.OrganizationId));

        var count = await eligible.CountAsync(ct);
        var items = await eligible
            .OrderBy(x => x.pack.ExpiresAtUtc)
            .ThenBy(x => x.pack.Id)
            .Take(5)
            .Select(x => new TodayExpiringPackItem(
                x.pack.Id,
                x.patient.Id,
                x.patient.Name,
                x.pack.RemainingSessions,
                x.pack.ExpiresAtUtc!.Value,
                false
            ))
            .ToListAsync(ct);

        return new TodayExpiringPacks(count, items);
    }

    public async Task<IReadOnlyDictionary<Guid, TodayPreIntakeFlags>> GetPreIntakeFlagsAsync(
        Guid clinicId,
        IReadOnlyCollection<Guid> appointmentIds,
        DateTimeOffset nowUtc,
        bool onlineBookingLicensed,
        CancellationToken ct
    )
    {
        if (appointmentIds.Count == 0)
        {
            return new Dictionary<Guid, TodayPreIntakeFlags>();
        }

        var organizations = scope.Organizations(clinicId);
        var flags =
            from appointment in db.Appointments.AsNoTracking()
            where appointment.ClinicId == clinicId && appointmentIds.Contains(appointment.Id)
            let eligible = appointment.Origin == "Online"
                && organizations.Contains(appointment.OrganizationId)
                && db.Patients.Any(patient =>
                    patient.Id == appointment.PatientId
                    && patient.OrganizationId == appointment.OrganizationId
                    && patient.Active
                    && !patient.IsAnonymized
                )
            let submitted = db.AppointmentPreIntakes.Any(intake =>
                intake.AppointmentId == appointment.Id
                && intake.ClinicId == appointment.ClinicId
                && intake.OrganizationId == appointment.OrganizationId
                && intake.PatientId == appointment.PatientId
                && intake.Status == PreIntakeStatus.Submitted
            )
            select new
            {
                AppointmentId = appointment.Id,
                HasPreIntake = eligible && submitted,
                PreIntakePending = onlineBookingLicensed
                    && eligible
                    && !submitted
                    && appointment.PortalRequestOwnerId != null
                    && !appointment.PendingApproval
                    && (
                        appointment.Status == AppointmentStatus.Scheduled
                        || appointment.Status == AppointmentStatus.Confirmed
                    )
                    && appointment.StartsAt > nowUtc
                    && db.OnlineBookingSettings.Any(s => s.ClinicId == clinicId && s.PreIntakeEnabled),
            };

        return await flags.ToDictionaryAsync(
            x => x.AppointmentId,
            x => new TodayPreIntakeFlags(x.HasPreIntake, x.PreIntakePending),
            ct
        );
    }
}
