using System.Globalization;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace GabineteFlow.Communications;

internal static class BirthdaySchedule
{
    public const string MessageType = "birthday";

    public static bool Matches(DateOnly birthDate, DateOnly today) =>
        birthDate <= today
        && (
            birthDate.Month == today.Month && birthDate.Day == today.Day
            || birthDate.Month == 2
                && birthDate.Day == 29
                && !DateTime.IsLeapYear(today.Year)
                && today.Month == 2
                && today.Day == 28
        );

    public static (DateOnly Day, DateTimeOffset Noon, DateTimeOffset End) Window(
        DateTimeOffset now,
        string timeZone
    )
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        return (
            day,
            OutboxProcessor.LocalToUtc(day.ToDateTime(new(12, 0)), zone),
            OutboxProcessor.LocalToUtc(day.AddDays(1).ToDateTime(TimeOnly.MinValue), zone)
        );
    }

    /// <summary>First name and GSM-7 letters: "Maria da Conceição Simões" would make it two UCS-2 segments.</summary>
    public static string Content(string patientName, string clinicName)
    {
        var first = patientName.Split(
            ' ',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
        );
        var name = SmsSegmentEstimator.ToGsm(first.Length > 0 ? first[0] : patientName.Trim());
        return $"Parabens, {name}! A equipa de {SmsSegmentEstimator.ToGsm(clinicName)} deseja-lhe um feliz aniversario.";
    }

    public static string Key(Guid organization, Guid patient, int year) =>
        $"birthday:{organization:N}:{patient:N}:{year.ToString(CultureInfo.InvariantCulture)}";
}

/// <summary>Plans today's XD birthdays in the persistent outbox; never sends directly.</summary>
internal sealed class BirthdayDispatcher(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<BirthdayDispatcher> logger
) : BackgroundService
{
    internal sealed record BirthdayRecipient(
        Guid Id,
        string Name,
        string? Phone,
        bool Active,
        bool IsAnonymized,
        DateOnly? BirthDate
    );

    internal sealed record BirthdayLink(Guid ClinicId, Guid PatientId, Guid ConnectionId, string CustomerKey);

    private sealed record BirthdaySettings(bool SmsEnabled, bool BirthdaySmsEnabled);

    private sealed record BirthdayClinic(string Name, string TimeZone);

    internal sealed record BirthdayConsent(Guid PatientId, bool BirthdaySmsAllowed);

    internal sealed record ClinicPlanContext(
        Guid ClinicId,
        Guid OrganizationId,
        string ClinicName,
        (DateOnly Day, DateTimeOffset Noon, DateTimeOffset End) Window,
        DateTimeOffset Now
    );

    internal sealed record BirthdayPageContext(
        HashSet<Guid> LinkedPatientIds,
        List<BirthdayLink> ClinicLinks,
        BirthdaySourceSnapshot? XdSnapshot,
        Dictionary<Guid, Guid> LastVisits,
        HashSet<Guid> SendingClinics,
        Dictionary<Guid, BirthdayConsent> Preferences,
        HashSet<string> ExistingKeys,
        HashSet<string> ReplannableKeys
    );

    internal sealed record BirthdayCandidate(
        Guid ClinicId,
        Guid OrganizationId,
        Guid PatientId,
        string PatientName,
        string Phone,
        string Content,
        string EventKey,
        int Segments,
        Guid? ConnectionId,
        DateTimeOffset Noon,
        DateTimeOffset End,
        DateTimeOffset Now
    );

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), clock, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunOnceAsync(stoppingToken);
                }
                catch (Exception ex)
                    when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    logger.LogError("Birthday planning failed ({ErrorType}).", ex.GetType().Name);
                }
                await Task.Delay(TimeSpan.FromMinutes(15), clock, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ICommunicationsDatabase>().Context;
        var clinics = await db.Set<ClinicOrganization>()
            .AsNoTracking()
            .OrderBy(x => x.ClinicId)
            .ToListAsync(ct);
        var total = 0;
        foreach (var clinic in clinics)
        {
            try
            {
                total += await PlanClinicAsync(clinic.ClinicId, clinic.OrganizationId, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(
                    "Birthday planning failed for clinic {ClinicId} ({ErrorType}).",
                    clinic.ClinicId,
                    ex.GetType().Name
                );
            }
        }
        return total;
    }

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
            return 0;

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
            return 0;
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
            return 0;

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

    private async Task<int> PlanAllPatientPagesAsync(
        DbContext db,
        IBirthdaySource? source,
        ClinicPlanContext clinicContext,
        Dictionary<string, int> counts,
        CancellationToken ct
    )
    {
        const int pageSize = 200;
        var queued = 0;
        Guid? afterId = null;
        while (true)
        {
            var patients = await LoadPatientPageAsync(
                db,
                clinicContext.OrganizationId,
                afterId,
                pageSize,
                ct
            );
            if (patients.Count == 0)
                break;
            var pageContext = await LoadPageContextAsync(db, source, clinicContext, patients, ct);
            foreach (var patient in patients)
            {
                var (candidate, skipReason) = EvaluatePatientBirthday(clinicContext, pageContext, patient);
                if (skipReason is not null)
                {
                    IncrementCount(counts, skipReason);
                    continue;
                }
                if (await TryQueueBirthdayMessageAsync(db, candidate!, pageContext, counts, ct))
                    queued++;
            }
            if (patients.Count < pageSize)
                break;
            // Keyset cursor on Id prevents concurrent inserts or deletes on earlier pages from skipping rows.
            afterId = patients[^1].Id;
        }
        return queued;
    }

    private async Task<(bool Loaded, IReadOnlyDictionary<string, string?>? Settings)> TryLoadSmsAccountAsync(
        IServiceProvider services,
        DbContext db,
        Guid clinicId,
        Guid organizationId,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        if (services.GetService<ISmsAccountSource>() is not { } accounts)
            return (true, null);
        try
        {
            return (true, await accounts.LoadAsync(organizationId, ct));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var (errorType, errorCode) = OutboxProcessor.DescribeFailure(ex);
            logger.LogWarning(
                "Birthday SMS account unreadable for clinic {ClinicId} ({ErrorType}, {ErrorCode}).",
                clinicId,
                errorType,
                errorCode
            );
            await ReportClinicResultAsync(
                db,
                clinicId,
                now,
                "Configuração SMS indisponível; nenhum aniversário agendado.",
                ct
            );
            return (false, null);
        }
    }

    private static async Task<bool> CheckClinicChannelAndLicenceAsync(
        IServiceProvider services,
        DbContext db,
        Guid clinicId,
        Guid organizationId,
        BirthdaySettings settings,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var gate = services.GetRequiredService<IDeliveryGate>();
        if (!settings.SmsEnabled || !gate.ChannelReady("sms"))
        {
            await ReportClinicResultAsync(
                db,
                clinicId,
                now,
                "SMS por configurar ou desligado; nenhum aniversário agendado.",
                ct
            );
            return false;
        }
        var licensing = services.GetRequiredService<ICommunicationsLicensing>();
        if (
            !await licensing.IsLicensedAsync(organizationId, ct)
            || !await licensing.IsChannelLicensedAsync(organizationId, "sms", ct)
        )
        {
            await ReportClinicResultAsync(db, clinicId, now, "Comunicações indisponíveis na subscrição.", ct);
            return false;
        }
        return true;
    }

    private static Task<List<BirthdayRecipient>> LoadPatientPageAsync(
        DbContext db,
        Guid organizationId,
        Guid? afterId,
        int pageSize,
        CancellationToken ct
    )
    {
        var query = db.Set<Patient>().AsNoTracking().Where(x => x.OrganizationId == organizationId);
        if (afterId is { } lastId)
            query = query.Where(x => x.Id.CompareTo(lastId) > 0);
        return query
            .OrderBy(x => x.Id)
            .Take(pageSize)
            .Select(x => new BirthdayRecipient(x.Id, x.Name, x.Phone, x.Active, x.IsAnonymized, x.BirthDate))
            .ToListAsync(ct);
    }

    private async Task<BirthdayPageContext> LoadPageContextAsync(
        DbContext db,
        IBirthdaySource? source,
        ClinicPlanContext clinicContext,
        List<BirthdayRecipient> patients,
        CancellationToken ct
    )
    {
        var ids = patients.Select(x => x.Id).ToArray();
        var activeIds = patients.Where(x => x.Active && !x.IsAnonymized).Select(x => x.Id).ToArray();
        var pageLinks = await db.Set<ExternalCustomerReference>()
            .AsNoTracking()
            .Where(x => ids.Contains(x.PatientId))
            .Select(x => new BirthdayLink(x.ClinicId, x.PatientId, x.ConnectionId, x.CustomerKey))
            .ToListAsync(ct);
        var linkedPatientIds = pageLinks.Select(x => x.PatientId).ToHashSet();
        var clinicLinks = pageLinks
            .Where(x => x.ClinicId == clinicContext.ClinicId && activeIds.Contains(x.PatientId))
            .ToList();
        var snapshot = await ReadXdSnapshotAsync(source, clinicContext.ClinicId, clinicLinks, ct);

        var (lastVisits, sendingClinics) = await LoadLastVisitClinicsAsync(
            db,
            clinicContext.OrganizationId,
            ids,
            ct
        );
        var preferences = await db.Set<CommunicationPreferences>()
            .AsNoTracking()
            .Where(x => x.OrganizationId == clinicContext.OrganizationId && ids.Contains(x.PatientId))
            .Select(x => new BirthdayConsent(x.PatientId, x.BirthdaySmsAllowed))
            .ToDictionaryAsync(x => x.PatientId, ct);
        var keys = ids.Select(id =>
                BirthdaySchedule.Key(clinicContext.OrganizationId, id, clinicContext.Window.Day.Year)
            )
            .ToArray();
        var replannable = BirthdayReplanning
            .EligibleRows(db, clinicContext.OrganizationId)
            .Where(x => x.ExpiresAt <= clinicContext.Window.Noon);
        var existing = await db.Set<OutboxMessage>()
            .AsNoTracking()
            .Where(x =>
                x.OrganizationId == clinicContext.OrganizationId
                && x.Channel == "sms"
                && keys.Contains(x.EventKey)
            )
            .Select(x => new { x.EventKey, CanReplan = replannable.Any(row => row.Id == x.Id) })
            .ToListAsync(ct);

        return new BirthdayPageContext(
            linkedPatientIds,
            clinicLinks,
            snapshot,
            lastVisits,
            sendingClinics,
            preferences,
            existing.Where(x => !x.CanReplan).Select(x => x.EventKey).ToHashSet(StringComparer.Ordinal),
            existing.Where(x => x.CanReplan).Select(x => x.EventKey).ToHashSet(StringComparer.Ordinal)
        );
    }

    private static async Task<(
        Dictionary<Guid, Guid> LastVisits,
        HashSet<Guid> SendingClinics
    )> LoadLastVisitClinicsAsync(DbContext db, Guid organizationId, Guid[] patientIds, CancellationToken ct)
    {
        // A patient without an XD link signs with the clinic they last visited, not with whichever runs first,
        // unless that clinic sends no birthdays: the message is mandatory, so another clinic still sends it.
        var lastVisits = await db.Set<Appointment>()
            .AsNoTracking()
            .Where(x =>
                x.OrganizationId == organizationId
                && patientIds.Contains(x.PatientId)
                && !x.PendingApproval
                && x.Status != AppointmentStatus.Cancelled
            )
            .GroupBy(x => x.PatientId)
            .Select(x => new
            {
                PatientId = x.Key,
                ClinicId = x.OrderByDescending(a => a.StartsAt).Select(a => a.ClinicId).First(),
            })
            .ToDictionaryAsync(x => x.PatientId, x => x.ClinicId, ct);
        var visitedClinics = lastVisits.Values.Distinct().ToArray();
        var sendingClinics = (
            await db.Set<CommunicationSettings>()
                .AsNoTracking()
                .Where(x => visitedClinics.Contains(x.ClinicId) && x.SmsEnabled && x.BirthdaySmsEnabled)
                .Select(x => x.ClinicId)
                .ToListAsync(ct)
        ).ToHashSet();
        return (lastVisits, sendingClinics);
    }

    private async Task<BirthdaySourceSnapshot?> ReadXdSnapshotAsync(
        IBirthdaySource? source,
        Guid clinicId,
        List<BirthdayLink> links,
        CancellationToken ct
    )
    {
        if (source is null || links.Count == 0)
            return null;
        try
        {
            return await source.ReadAsync(
                clinicId,
                links.Select(x => x.CustomerKey).Distinct().ToArray(),
                ct
            );
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(
                "Birthday XD read failed for clinic {ClinicId} ({ErrorType}).",
                clinicId,
                ex.GetType().Name
            );
            return null;
        }
    }

    internal static (BirthdayCandidate? Candidate, string? SkipReason) EvaluatePatientBirthday(
        ClinicPlanContext clinicContext,
        BirthdayPageContext pageContext,
        BirthdayRecipient patient
    )
    {
        if (!patient.Active || patient.IsAnonymized)
            return (null, "Inativos");

        var (birthDate, link, dateSkipReason) = ResolvePatientBirthDate(clinicContext, pageContext, patient);
        if (dateSkipReason is not null)
            return (null, dateSkipReason);
        if (birthDate is null || birthDate > clinicContext.Window.Day)
            return (null, link is null ? "Sem data válida na ficha" : "Sem data XD válida");
        if (!BirthdaySchedule.Matches(birthDate.Value, clinicContext.Window.Day))
            return (null, "Aniversário noutro dia");
        if (pageContext.Preferences.TryGetValue(patient.Id, out var choice) && !choice.BirthdaySmsAllowed)
            return (null, "Recusas");

        var phone = TryNormalizeBirthdayPhone(patient.Phone);
        if (phone is null)
            return (null, "Sem telemóvel válido");

        var key = BirthdaySchedule.Key(
            clinicContext.OrganizationId,
            patient.Id,
            clinicContext.Window.Day.Year
        );
        if (pageContext.ExistingKeys.Contains(key))
            return (null, "Já agendados neste ano");

        var content = BirthdaySchedule.Content(patient.Name, clinicContext.ClinicName);
        var estimate = TryEstimateSms(content);
        if (estimate is null)
            return (null, "Texto SMS incompatível");

        var candidate = new BirthdayCandidate(
            clinicContext.ClinicId,
            clinicContext.OrganizationId,
            patient.Id,
            patient.Name,
            phone,
            content,
            key,
            estimate.Segments,
            link?.ConnectionId,
            clinicContext.Window.Noon,
            clinicContext.Window.End,
            clinicContext.Now
        );
        return (candidate, null);
    }

    private static (DateOnly? BirthDate, BirthdayLink? Link, string? SkipReason) ResolvePatientBirthDate(
        ClinicPlanContext clinicContext,
        BirthdayPageContext pageContext,
        BirthdayRecipient patient
    )
    {
        if (pageContext.LinkedPatientIds.Contains(patient.Id))
        {
            var link = pageContext.ClinicLinks.FirstOrDefault(x =>
                x.PatientId == patient.Id && x.ConnectionId == pageContext.XdSnapshot?.ConnectionId
            );
            if (
                link is null
                || pageContext.XdSnapshot is null
                || pageContext.XdSnapshot.ConnectionId == Guid.Empty
            )
                return (null, null, "Ligação ou data XD indisponível neste gabinete");

            var xdBirthDate = pageContext
                .XdSnapshot.Customers.FirstOrDefault(x =>
                    string.Equals(x.CustomerKey, link.CustomerKey, StringComparison.OrdinalIgnoreCase)
                )
                ?.BirthDate;
            return (xdBirthDate, link, null);
        }

        if (
            pageContext.LastVisits.TryGetValue(patient.Id, out var lastClinic)
            && lastClinic != clinicContext.ClinicId
            && pageContext.SendingClinics.Contains(lastClinic)
        )
            return (null, null, "A cargo de outro gabinete");

        return (patient.BirthDate, null, null);
    }

    private static string? TryNormalizeBirthdayPhone(string? rawPhone)
    {
        var phone = AppointmentNotificationPlanner.InternationalPhone(rawPhone);
        try
        {
            return RecipientGuard.NormalizeRecipient("sms", phone ?? "");
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static SmsEstimate? TryEstimateSms(string content)
    {
        try
        {
            return SmsSegmentEstimator.Estimate(content);
        }
        catch (DomainException)
        {
            return null;
        }
    }

    private static async Task<bool> TryQueueBirthdayMessageAsync(
        DbContext db,
        BirthdayCandidate candidate,
        BirthdayPageContext pageContext,
        Dictionary<string, int> counts,
        CancellationToken ct
    )
    {
        var message = OutboxMessage.Create(
            candidate.ClinicId,
            candidate.OrganizationId,
            "sms",
            candidate.Phone,
            candidate.PatientName,
            null,
            candidate.Content,
            candidate.EventKey,
            BirthdaySchedule.MessageType,
            notBefore: candidate.Noon,
            purpose: "promotional",
            segments: candidate.Segments,
            birthdayPatientId: candidate.PatientId,
            birthdayConnectionId: candidate.ConnectionId,
            expiresAt: candidate.End,
            createdAt: candidate.Now
        );
        if (pageContext.ReplannableKeys.Contains(candidate.EventKey))
        {
            var replanned = await BirthdayReplanning.TryRescheduleAsync(db, message, ct);
            pageContext.ExistingKeys.Add(candidate.EventKey);
            IncrementCount(counts, replanned ? "Reagendados" : "Já agendados neste ano");
            return replanned;
        }

        db.Set<OutboxMessage>().Add(message);
        try
        {
            await db.SaveChangesAsync(ct);
            pageContext.ExistingKeys.Add(candidate.EventKey);
            IncrementCount(counts, "Agendados");
            return true;
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.Entry(message).State = EntityState.Detached;
            pageContext.ExistingKeys.Add(candidate.EventKey);
            IncrementCount(counts, "Já agendados neste ano");
            return false;
        }
    }

    private static Task ReportClinicResultAsync(
        DbContext db,
        Guid clinicId,
        DateTimeOffset now,
        string result,
        CancellationToken ct
    ) =>
        db.Set<CommunicationSettings>()
            .Where(x => x.ClinicId == clinicId)
            .ExecuteUpdateAsync(
                set =>
                    set.SetProperty(x => x.BirthdayCheckedAt, now)
                        .SetProperty(x => x.BirthdayLastResult, result),
                ct
            );

    private static void IncrementCount(Dictionary<string, int> counts, string reason) =>
        counts[reason] = counts.GetValueOrDefault(reason) + 1;
}
