using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Application.Services;

/// <summary>Equipment usage over a recent period; the clinic timezone defines the day boundaries.</summary>
public sealed class EquipmentUtilizationService(
    IEquipmentRepository store,
    IWorkspaceCatalogRepository clinicStore,
    TimeProvider clock
)
{
    public Task<EquipmentUtilizationReport> GetAsync(Guid clinicId, string? period, CancellationToken ct)
    {
        return GetAsync(clinicId, period, clock.GetUtcNow(), null, ct);
    }

    internal Task<EquipmentUtilizationReport> GetForPortalAsync(
        Guid clinicId,
        IReadOnlyList<Guid> publicEquipmentIds,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        return GetAsync(clinicId, "7d", now, publicEquipmentIds, ct);
    }

    private async Task<EquipmentUtilizationReport> GetAsync(
        Guid clinicId,
        string? period,
        DateTimeOffset now,
        IReadOnlyList<Guid>? publicEquipmentIds,
        CancellationToken ct
    )
    {
        // Only an omitted parameter selects the default; a supplied blank value is invalid input.
        if (period is not null && string.IsNullOrWhiteSpace(period))
        {
            throw new DomainException("Período inválido. Use 7d, 30d ou month.");
        }

        var key = period ?? "30d";
        var workspace = await clinicStore.GetWorkspaceAsync(clinicId, ct);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(workspace.TimeZone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var (fromDate, toDate) = key switch
        {
            "7d" => (today.AddDays(-6), today),
            "30d" => (today.AddDays(-29), today),
            "month" => (new DateOnly(today.Year, today.Month, 1), today),
            _ => throw new DomainException("Período inválido. Use 7d, 30d ou month."),
        };

        var periodStartUtc = ToUtc(fromDate, zone);
        var periodEndUtc = publicEquipmentIds is null ? ToUtc(toDate.AddDays(1), zone) : now;
        var items = await store.GetUtilizationAsync(
            clinicId,
            fromDate,
            toDate,
            periodStartUtc,
            periodEndUtc,
            now,
            publicEquipmentIds,
            ct
        );
        return new EquipmentUtilizationReport(key, fromDate, toDate, workspace.TimeZone, items);
    }

    private static DateTimeOffset ToUtc(DateOnly date, TimeZoneInfo zone)
    {
        return Rules.LocalDayStartUtc(date, zone);
    }
}
