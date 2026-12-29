using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Communications;

internal sealed partial class BirthdayDispatcher
{
    private async Task<int> PlanClinicAsync(Guid clinicId, Guid organizationId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<ICommunicationsDatabase>().Context;
        var settings = await db.Set<CommunicationSettings>()
            .AsNoTracking()
            .Where(x => x.ClinicId == clinicId)
            .Select(x => new BirthdaySettings(x.SmsEnabled, x.BirthdaySmsEnabled))
            .SingleOrDefaultAsync(ct);
        if (settings is null)
        {
            return 0;
        }

        var now = clock.GetUtcNow();
        if (!settings.BirthdaySmsEnabled)
        {
            await ReportClinicResultAsync(db, clinicId, now, "Automação desligada.", ct);
            return 0;
        }

        var (accountLoaded, accountSettings) = await TryLoadSmsAccountAsync(
            services,
            db,
            clinicId,
            organizationId,
            now,
            ct
        );
        if (!accountLoaded)
        {
            return 0;
        }

        using var account = services.GetService<SmsAccountConfiguration>()?.Begin(accountSettings);
        if (
            !await CheckClinicChannelAndLicenceAsync(
                services,
                db,
                clinicId,
                organizationId,
                settings,
                now,
                ct
            )
        )
        {
            return 0;
        }

        return await PlanClinicWindowAsync(services, db, clinicId, organizationId, now, ct);
    }

    private async Task<int> PlanClinicWindowAsync(
        IServiceProvider services,
        DbContext db,
        Guid clinicId,
        Guid organizationId,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var clinic = await db.Set<Clinic>()
            .AsNoTracking()
            .Where(x => x.Id == clinicId)
            .Select(x => new BirthdayClinic(x.Name, x.TimeZone))
            .SingleAsync(ct);
        var clinicContext = new ClinicPlanContext(
            clinicId,
            organizationId,
            clinic.Name,
            BirthdaySchedule.Window(now, clinic.TimeZone),
            now
        );
        if (
            RestoredSmsPlanning.Blocks(
                services.GetService<Microsoft.Extensions.Configuration.IConfiguration>(),
                clinicContext.Window.Noon
            )
        )
        {
            await ReportClinicResultAsync(db, clinicId, now, RestoredSmsPlanning.Reason, ct);
            return 0;
        }

        var source = services.GetService<IBirthdaySource>();
        var counts = new Dictionary<string, int>();
        var queued = await PlanAllPatientPagesAsync(db, source, clinicContext, counts, ct);

        var summary =
            counts.Count == 0
                ? "Sem pacientes para verificar."
                : string.Join("; ", counts.Select(x => $"{x.Key}: {x.Value}"));
        await ReportClinicResultAsync(db, clinicId, now, summary, ct);
        return queued;
    }
}
