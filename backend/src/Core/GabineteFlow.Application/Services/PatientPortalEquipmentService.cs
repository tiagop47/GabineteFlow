using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Application.Services;

public sealed class PatientPortalEquipmentService(
    IOnlineBookingConfigurationRepository configuration,
    IOnlineBookingPublicCatalogRepository catalog,
    EquipmentUtilizationService utilization,
    TimeProvider clock
)
{
    public async Task<PatientPortalEquipmentResponse> ListAsync(
        PublicBookingTarget target,
        string portalOwnerId,
        string verifiedEmail,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(portalOwnerId) || string.IsNullOrWhiteSpace(verifiedEmail))
        {
            throw new UnauthorizedAccessException();
        }

        var settings =
            await configuration.GetSettingsAsync(target.ClinicId, ct) ?? throw new NotFoundException();
        var machines = await catalog.ListPublishedEquipmentForBookingAsync(target.ClinicId, ct);
        var now = clock.GetUtcNow();
        if (machines.Count == 0)
        {
            return new PatientPortalEquipmentResponse([], now);
        }

        var report = await utilization.GetForPortalAsync(
            target.ClinicId,
            machines.Select(x => x.Id).ToArray(),
            now,
            ct
        );
        var equipmentById = report.Items.ToDictionary(x => x.Id);
        var publicServices = settings.Enabled
            ? await configuration.ListServicesAsync(target.ClinicId, settings.ServiceIds, ct)
            : [];
        var servicesByEquipment = publicServices.ToLookup(
            x => x.EquipmentId,
            x => new PublicPortalEquipmentService(x.Id, x.Name, x.DurationMinutes)
        );
        var items = new List<PatientPortalEquipmentItem>();
        foreach (var entry in machines)
        {
            if (!equipmentById.TryGetValue(entry.Id, out var equipment))
            {
                continue;
            }

            decimal? percent =
                !equipment.InMaintenance && equipment.UtilizationPercent is { } usage
                    ? (decimal)Math.Clamp(usage, 0, 100)
                    : null;
            items.Add(
                new PatientPortalEquipmentItem(
                    entry.Id,
                    entry.Name,
                    string.IsNullOrWhiteSpace(equipment.PublicDescription)
                        ? null
                        : equipment.PublicDescription.Trim(),
                    equipment.InMaintenance,
                    entry.ImageUrl,
                    percent,
                    percent switch
                    {
                        null => "unavailable",
                        < 35 => "low",
                        <= 70 => "moderate",
                        _ => "high",
                    },
                    "Últimos 7 dias",
                    servicesByEquipment[entry.Id].ToArray()
                )
            );
        }

        return new PatientPortalEquipmentResponse(
            items
                .OrderBy(x => x.InMaintenance)
                .ThenBy(x =>
                    x.DemandLevel switch
                    {
                        "low" => 0,
                        "moderate" => 1,
                        "high" => 2,
                        _ => 3,
                    }
                )
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            now
        );
    }
}
