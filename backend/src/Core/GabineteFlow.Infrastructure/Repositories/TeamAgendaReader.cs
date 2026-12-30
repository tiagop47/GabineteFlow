using System.Data;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Domain.Security;
using GabineteFlow.Persistence.Postgres;
using GabineteFlow.Scheduling;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class TeamAgendaReader(
    ApplicationDbContext db,
    ICallerContextAccessor? caller = null,
    AppointmentConfirmationOptions? confirmation = null,
    TimeProvider? clock = null
) : ITeamAgendaReader
{
    public async Task<TeamAgenda> ReadAsync(
        Guid clinic,
        DateTimeOffset rangeStart,
        DateTimeOffset to,
        CancellationToken ct
    )
    {
        // Supports a local week including a DST transition. Never silently omit expected clients.
        if (to <= rangeStart || to - rangeStart > TimeSpan.FromDays(8))
        {
            throw new DomainException("Consulte um intervalo positivo até 8 dias.");
        }

        await using var snapshot =
            db.Database.IsNpgsql() && db.Database.CurrentTransaction is null
                ? await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct)
                : null;
        if (snapshot is not null)
        {
            await db.Database.ReadOnlyTransactionAsync(ct);
        }

        // Bound the agenda before looking up patient details, so the planner can use their keys.
        var appointments = await db
            .Appointments.AsNoTracking()
            .Where(appointment =>
                appointment.ClinicId == clinic
                && !appointment.PendingApproval
                && appointment.StartsAt < to
                && appointment.EndsAt > rangeStart
                && appointment.StartsAt > rangeStart.AddMinutes(-Rules.MaxDurationMinutes)
            )
            .OrderBy(appointment => appointment.StartsAt)
            .ThenBy(appointment => appointment.Id)
            .Select(appointment => new
            {
                appointment.Id,
                appointment.OrganizationId,
                appointment.PatientId,
                appointment.ServiceId,
                appointment.ServiceName,
                appointment.PractitionerId,
                PractitionerName = appointment.Practitioner.Name,
                appointment.StartsAt,
                appointment.EndsAt,
                appointment.Status,
                appointment.Version,
                appointment.Attendance,
                appointment.Origin,
                appointment.PendingApproval,
                appointment.RescheduleRequestedAtUtc,
                appointment.RescheduleRequestNote,
            })
            .Take(5001)
            .ToListAsync(ct);
        if (appointments.Count > 5000)
        {
            throw new DomainException("Demasiadas marcações. Consulte um intervalo mais curto.");
        }

        var items = new List<TeamAgendaItem>(appointments.Count);
        if (appointments.Count > 0)
        {
            // The clinic foreign key gives all its appointments the same organization.
            var organizationId = appointments[0].OrganizationId;
            var patientIds = appointments.Select(x => x.PatientId).Distinct().ToArray();
            var patients = await db
                .Patients.AsNoTracking()
                .Where(x => x.OrganizationId == organizationId && patientIds.Contains(x.Id))
                .Select(x => new
                {
                    x.OrganizationId,
                    x.Id,
                    x.Name,
                    x.Phone,
                })
                .ToDictionaryAsync(x => (x.OrganizationId, x.Id), ct);

            var now = (clock ?? TimeProvider.System).GetUtcNow();
            foreach (var appointment in appointments)
            {
                if (
                    !patients.TryGetValue(
                        (appointment.OrganizationId, appointment.PatientId),
                        out var patient
                    )
                )
                {
                    continue;
                }

                var token =
                    confirmation is not null
                    && !appointment.PendingApproval
                    && appointment.Status is AppointmentStatus.Scheduled or AppointmentStatus.Confirmed
                    && appointment.StartsAt > now
                        ? AppointmentConfirmationToken.Create(
                            clinic,
                            appointment.Id,
                            appointment.StartsAt,
                            AppointmentConfirmationToken.DefaultExpiry(
                                appointment.StartsAt,
                                appointment.EndsAt
                            ),
                            confirmation.SigningKey
                        )
                        : null;

                items.Add(
                    new TeamAgendaItem(
                        appointment.Id,
                        patient.Id,
                        patient.Name,
                        patient.Phone,
                        appointment.ServiceId,
                        appointment.ServiceName,
                        appointment.PractitionerId,
                        appointment.PractitionerName,
                        appointment.StartsAt,
                        appointment.EndsAt,
                        appointment.Status,
                        appointment.Version,
                        appointment.Attendance,
                        appointment.Origin,
                        appointment.PendingApproval,
                        appointment.RescheduleRequestedAtUtc,
                        appointment.RescheduleRequestNote,
                        token
                    )
                );
            }
        }

        var booked = items.Select(x => x.PractitionerId).Distinct().ToArray();
        var organizationMode = caller?.CurrentTenant is not null;
        var activeTeam = TeamPractitioners.Active(db, clinic).Select(x => x.Id);
        var resources = await db
            .Practitioners.AsNoTracking()
            .Where(x =>
                x.ClinicId == clinic
                && ((organizationMode ? activeTeam.Contains(x.Id) : x.Active) || booked.Contains(x.Id))
            )
            .OrderBy(x => x.Name)
            .ThenBy(x => x.Id)
            .Select(x => new AgendaResource(
                x.Id,
                x.Name,
                organizationMode ? activeTeam.Contains(x.Id) : x.Active,
                !organizationMode
                    || db.PractitionerStaffLinks.Any(l => l.ClinicId == clinic && l.PractitionerId == x.Id)
            ))
            .ToListAsync(ct);
        if (snapshot is not null)
        {
            await snapshot.CommitAsync(ct);
        }

        return new TeamAgenda(resources, items);
    }
}
