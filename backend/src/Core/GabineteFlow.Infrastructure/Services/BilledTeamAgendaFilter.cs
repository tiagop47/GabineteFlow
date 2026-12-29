using GabineteFlow.Application.Abstractions;
using GabineteFlow.Domain.Commercial;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Infrastructure.Services;

/// <summary>
///     Team board for employees granted <c>StaffPermissions.TeamAgendaBilled</c>: every appointment of their own,
///     and a colleague's only when the patient's XD customer has a sales invoice on that local day. XD does not
///     link invoices to appointments, so customer and day are the match. Fails closed: if XD cannot answer or the
///     company's XD licence is revoked, colleagues' appointments are hidden.
/// </summary>
public sealed class BilledTeamAgendaFilter(
    ApplicationDbContext db,
    IXdIntegrationService xd,
    AgendaAccessContext scope,
    IOrganizationModules modules,
    ILogger<BilledTeamAgendaFilter> logger
) : IBilledTeamAgendaFilter
{
    public async Task<TeamAgenda> ApplyAsync(Guid clinic, TeamAgenda agenda, CancellationToken ct)
    {
        if (!scope.TeamBoardBilledOnly)
        {
            return agenda;
        }

        var colleagues = agenda.Appointments.Where(x => x.PractitionerId != scope.PractitionerId).ToList();
        var billed = new HashSet<Guid>();
        if (colleagues.Count > 0)
        {
            try
            {
                billed = await BilledAsync(clinic, colleagues, ct);
            }
            catch (Exception ex) when (ex is XdUnavailableException or XdNotConfiguredException)
            {
                logger.LogWarning(
                    "Billed team agenda without XD answer clinic={ClinicId}: colleagues hidden",
                    clinic
                );
            }
        }

        return agenda with
        {
            Appointments = agenda
                .Appointments.Where(x => x.PractitionerId == scope.PractitionerId || billed.Contains(x.Id))
                .ToList(),
        };
    }

    private async Task<HashSet<Guid>> BilledAsync(
        Guid clinic,
        IReadOnlyList<TeamAgendaItem> colleagues,
        CancellationToken ct
    )
    {
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == clinic)
            .Select(x => (Guid?)x.OrganizationId)
            .SingleOrDefaultAsync(ct);
        if (organization is not { } id || !await modules.HasModuleAsync(id, ModuleCatalog.XdSync, ct))
        {
            return [];
        }

        var connection = xd.ConnectionId;
        var patients = colleagues.Select(x => x.PatientId).Distinct().ToList();
        var references = await db
            .CustomerReferences.AsNoTracking()
            .Where(x =>
                x.ClinicId == clinic && x.ConnectionId == connection && patients.Contains(x.PatientId)
            )
            .Select(x => new { x.PatientId, x.CustomerKey })
            .ToListAsync(ct);
        if (references.Count == 0)
        {
            return [];
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(
            await db.Clinics.Where(x => x.Id == clinic).Select(x => x.TimeZone).SingleAsync(ct)
        );

        DateOnly Day(DateTimeOffset at)
        {
            return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
        }

        var invoiced = (
            await xd.GetBilledDaysAsync(
                references.Select(x => x.CustomerKey).ToArray(),
                colleagues.Min(x => Day(x.StartsAt)),
                colleagues.Max(x => Day(x.StartsAt)),
                ct
            )
        )
            .Select(x => (Key: x.CustomerKey.ToUpperInvariant(), x.Date))
            .ToHashSet();
        var keys = references.ToLookup(x => x.PatientId, x => x.CustomerKey.ToUpperInvariant());
        return colleagues
            .Where(item => keys[item.PatientId].Any(key => invoiced.Contains((key, Day(item.StartsAt)))))
            .Select(x => x.Id)
            .ToHashSet();
    }
}
