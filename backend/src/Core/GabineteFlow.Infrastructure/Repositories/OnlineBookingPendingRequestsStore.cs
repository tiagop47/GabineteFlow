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

internal sealed class OnlineBookingPendingRequestsStore(ApplicationDbContext db)
{
    internal async Task<PendingOnlineRequest> ProjectPendingSingleAsync(
        Guid clinic,
        Guid appointmentId,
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
            where appointment.ClinicId == clinic && appointment.Id == appointmentId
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
                practitioner.Name,
                null,
                appointment.PortalRequestOwnerId != null && patient.Active && !patient.IsAnonymized,
                appointment.ProposalStatus,
                appointment.ProposalVersion,
                appointment.ProposedStartsAt,
                appointment.ProposedEndsAt,
                appointment.ProposalExpiresAt
            )
        ).SingleAsync(ct);

    public async Task<IReadOnlyList<PendingOnlineRequest>> ListPendingAsync(
        Guid clinic,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var pending = await (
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
                && (
                    appointment.ProposalStatus == AppointmentProposalStatus.Proposed
                        ? appointment.ProposalExpiresAt > now && appointment.ProposedEndsAt > now
                        : appointment.OnlineRequestExpiresAt > now
                            && appointment.EndsAt > now
                            && appointment.StartsAt
                                > now.AddMinutes(-GabineteFlow.Domain.Rules.MaxDurationMinutes)
                )
            orderby appointment.ProposalStatus == AppointmentProposalStatus.Proposed
            && appointment.ProposedStartsAt != null
                ? appointment.ProposedStartsAt.Value
                : appointment.StartsAt, appointment.Id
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
                practitioner.Name,
                null,
                appointment.PortalRequestOwnerId != null && patient.Active && !patient.IsAnonymized,
                appointment.ProposalStatus,
                appointment.ProposalVersion,
                appointment.ProposedStartsAt,
                appointment.ProposedEndsAt,
                appointment.ProposalExpiresAt
            )
        )
            .Take(200)
            .ToListAsync(ct);
        return await WithPossibleDuplicatesAsync(clinic, pending, ct);
    }

    // Only suggestions for the reception: the request stays on its own record until a person chooses.
    internal async Task<IReadOnlyList<PendingOnlineRequest>> WithPossibleDuplicatesAsync(
        Guid clinic,
        List<PendingOnlineRequest> pending,
        CancellationToken ct
    )
    {
        if (pending.Count == 0)
            return pending;
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == clinic)
            .Select(x => x.OrganizationId)
            .SingleAsync(ct);
        var own = pending.Select(x => x.PatientId).ToList();
        var phones = pending.SelectMany(x => PhoneForms(x.PatientPhone)).Distinct().ToList();
        var emails = pending
            .Where(x => x.PatientEmail is not null)
            .Select(x => x.PatientEmail!.ToLowerInvariant())
            .Distinct()
            .ToList();
        var candidates = await db
            .Patients.AsNoTracking()
            .Where(p =>
                p.OrganizationId == organization
                && p.Active
                && !own.Contains(p.Id)
                && (
                    (p.Phone != null && phones.Contains(p.Phone))
                    || (p.Email != null && emails.Contains(p.Email.ToLower()))
                )
            )
            .OrderBy(p => p.Name)
            .Take(200)
            .Select(p => new PossibleDuplicate(p.Id, p.Name, p.Phone, p.Email))
            .ToListAsync(ct);
        return pending
            .Select(request =>
                request with
                {
                    PossibleDuplicates = candidates
                        .Where(c =>
                            PhoneForms(request.PatientPhone).Contains(c.Phone)
                            || (
                                request.PatientEmail is not null
                                && string.Equals(
                                    request.PatientEmail,
                                    c.Email,
                                    StringComparison.OrdinalIgnoreCase
                                )
                            )
                        )
                        .Take(5)
                        .ToList(),
                }
            )
            .ToList();
    }

    private static string[] PhoneForms(string? phone)
    {
        var compact = string.Concat((phone ?? "").Where(c => char.IsAsciiDigit(c) || c == '+'));
        if (compact.StartsWith("00", StringComparison.Ordinal))
            compact = "+" + compact[2..];
        var local =
            compact.Length == 9 && compact.All(char.IsAsciiDigit) ? compact
            : compact.StartsWith("+351", StringComparison.Ordinal) && compact.Length == 13 ? compact[4..]
            : null;
        if (local is not null)
            return [local, "+351" + local, "351" + local, "00351" + local];
        // Never match an international contact by its last nine digits alone.
        return compact.StartsWith('+') && compact.Length is >= 10 and <= 16
            ? [compact, "00" + compact[1..]]
            : [];
    }

    public Task<int> CountPendingByPhoneAsync(
        Guid clinic,
        string phone,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var forms = PhoneForms(phone);
        return (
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
                && (
                    appointment.ProposalStatus == AppointmentProposalStatus.Proposed
                        ? appointment.ProposalExpiresAt > now && appointment.ProposedEndsAt > now
                        : appointment.OnlineRequestExpiresAt > now
                            && appointment.EndsAt > now
                            && appointment.StartsAt
                                > now.AddMinutes(-GabineteFlow.Domain.Rules.MaxDurationMinutes)
                )
                && patient.Phone != null
                && forms.Contains(patient.Phone)
            select appointment.Id
        ).CountAsync(ct);
    }
}
