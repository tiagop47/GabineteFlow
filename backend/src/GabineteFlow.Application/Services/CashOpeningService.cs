using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Services;

public sealed class CashOpeningService(
    ICashOpeningRepository store,
    IClinicRepository clinics,
    TimeProvider clock
)
{
    public async Task<CashOpeningStatus> GetStatusAsync(Guid clinic, CancellationToken ct)
    {
        var (today, zone) = await TodayAsync(clinic, ct);
        return await store.GetStatusAsync(clinic, today, zone, ct);
    }

    public async Task<CashOpeningStatus> OpenAsync(
        ClinicContext context,
        OpenCashRegister request,
        CancellationToken ct
    )
    {
        var (today, zone) = await TodayAsync(context.ClinicId, ct);
        await store.OpenAsync(context, request.Amount, today, zone, clock.GetUtcNow(), ct);
        return await store.GetStatusAsync(context.ClinicId, today, zone, ct);
    }

    private async Task<(DateOnly Today, TimeZoneInfo Zone)> TodayAsync(Guid clinic, CancellationToken ct)
    {
        var workspace = await clinics.GetWorkspaceAsync(clinic, ct);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(workspace.TimeZone);
        return (DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime), zone);
    }
}
