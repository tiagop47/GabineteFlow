using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Application.Services;

public sealed class CashOpeningService(
    ICashOpeningRepository store,
    IWorkspaceCatalogRepository clinics,
    TimeProvider clock
)
{
    public async Task<CashOpeningStatus> GetStatusAsync(
        Guid clinic,
        CancellationToken ct,
        DateOnly? date = null
    )
    {
        var (today, zone) = await TodayAsync(clinic, ct);
        if (date > today)
        {
            throw new DomainException("A data de abertura ainda não chegou.");
        }

        var status = await store.GetStatusAsync(clinic, date ?? today, zone, ct);
        return date is null ? status : status with { CurrentDate = today };
    }

    public async Task<CashOpeningStatus> OpenAsync(
        ClinicContext context,
        OpenCashRegister request,
        CancellationToken ct
    )
    {
        var zone = await ZoneAsync(context.ClinicId, ct);
        var now = clock.GetUtcNow();
        var today = LocalDate(now, zone);
        if (request.Date == default)
        {
            throw new DomainException("Indique a data da abertura de caixa.");
        }

        if (request.Date != today)
        {
            throw new ConflictException(
                "O dia da caixa mudou. Reveja a data e confirme a abertura novamente.",
                "CashOpeningDateChanged"
            );
        }

        await store.OpenAsync(context, request.Amount, today, zone, now, ct);
        return await store.GetStatusAsync(context.ClinicId, today, zone, ct);
    }

    private async Task<(DateOnly Today, TimeZoneInfo Zone)> TodayAsync(Guid clinic, CancellationToken ct)
    {
        var zone = await ZoneAsync(clinic, ct);
        return (LocalDate(clock.GetUtcNow(), zone), zone);
    }

    private async Task<TimeZoneInfo> ZoneAsync(Guid clinic, CancellationToken ct)
    {
        return TimeZoneInfo.FindSystemTimeZoneById((await clinics.GetWorkspaceAsync(clinic, ct)).TimeZone);
    }

    private static DateOnly LocalDate(DateTimeOffset instant, TimeZoneInfo zone)
    {
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime);
    }
}
