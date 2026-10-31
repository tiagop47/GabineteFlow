using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class TeamAgendaReader(ApplicationDbContext db, IHttpContextAccessor? http = null)
    : ITeamAgendaReader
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
            throw new DomainException("Consulte um intervalo positivo até 8 dias.");
        var items = await (
            from appointment in db.Appointments.AsNoTracking()
            where
                appointment.ClinicId == clinic
                && !appointment.PendingApproval
                && appointment.StartsAt < to
                && appointment.EndsAt > rangeStart
                && appointment.StartsAt > rangeStart.AddMinutes(-GabineteFlow.Domain.Rules.MaxDurationMinutes)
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
            orderby appointment.StartsAt, appointment.Id
            select new TeamAgendaItem(
                appointment.Id,
                patient.Id,
                patient.Name,
                patient.Phone,
                appointment.ServiceId,
                appointment.ServiceName,
                practitioner.Id,
                practitioner.Name,
                appointment.StartsAt,
                appointment.EndsAt,
                appointment.Status,
                appointment.Version,
                appointment.Attendance,
                appointment.Origin,
                appointment.PendingApproval
            )
        )
            .Take(5001)
            .ToListAsync(ct);
        if (items.Count > 5000)
            throw new DomainException("Demasiadas marcações. Consulte um intervalo mais curto.");
        var booked = items.Select(x => x.PractitionerId).Distinct().ToArray();
        var organizationMode = http?.HttpContext?.Features.Get<EstablishmentExecutionContext>() is not null;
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
        return new(resources, items);
    }
}
