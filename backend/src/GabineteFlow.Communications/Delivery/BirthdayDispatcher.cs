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
        DateTimeOffset Utc(DateOnly date, TimeOnly time) =>
            new(TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(time), zone), TimeSpan.Zero);
        return (day, Utc(day, new(12, 0)), Utc(day.AddDays(1), TimeOnly.MinValue));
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
    private sealed record BirthdayRecipient(
        Guid Id,
        string Name,
        string? Phone,
        bool Active,
        bool IsAnonymized,
        DateOnly? BirthDate
    );

    private sealed record BirthdayLink(Guid ClinicId, Guid PatientId, Guid ConnectionId, string CustomerKey);

    private sealed record BirthdaySettings(bool SmsEnabled, bool BirthdaySmsEnabled);

    private sealed record BirthdayClinic(string Name, string TimeZone);

    private sealed record BirthdayConsent(Guid PatientId, bool BirthdaySmsAllowed);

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
        async Task Report(string result) =>
            await db.Set<CommunicationSettings>()
                .Where(x => x.ClinicId == clinicId)
                .ExecuteUpdateAsync(
                    set =>
                        set.SetProperty(x => x.BirthdayCheckedAt, now)
                            .SetProperty(x => x.BirthdayLastResult, result),
                    ct
                );
        if (!settings.BirthdaySmsEnabled)
        {
            await Report("Automação desligada.");
            return 0;
        }
        var accountSettings = services.GetService<ISmsAccountSource>() is { } accounts
            ? await accounts.LoadAsync(organizationId, ct)
            : null;
        using var account = services.GetService<SmsAccountConfiguration>()?.Begin(accountSettings);
        var gate = services.GetRequiredService<IDeliveryGate>();
        if (!settings.SmsEnabled || !gate.ChannelReady("sms"))
        {
            await Report("SMS por configurar ou desligado; nenhum aniversário agendado.");
            return 0;
        }
        var licensing = services.GetRequiredService<ICommunicationsLicensing>();
        if (
            !await licensing.IsLicensedAsync(organizationId, ct)
            || !await licensing.IsChannelLicensedAsync(organizationId, "sms", ct)
        )
        {
            await Report("Comunicações indisponíveis na subscrição.");
            return 0;
        }
        var source = services.GetService<IBirthdaySource>();
        var clinic = await db.Set<Clinic>()
            .AsNoTracking()
            .Where(x => x.Id == clinicId)
            .Select(x => new BirthdayClinic(x.Name, x.TimeZone))
            .SingleAsync(ct);
        var window = BirthdaySchedule.Window(now, clinic.TimeZone);
        var counts = new Dictionary<string, int>();
        void Count(string reason) => counts[reason] = counts.GetValueOrDefault(reason) + 1;
        var queued = 0;
        for (var page = 0; ; page++)
        {
            var patients = await db.Set<Patient>()
                .AsNoTracking()
                .Where(x => x.OrganizationId == organizationId)
                .OrderBy(x => x.Id)
                .Skip(page * 200)
                .Take(200)
                .Select(x => new BirthdayRecipient(
                    x.Id,
                    x.Name,
                    x.Phone,
                    x.Active,
                    x.IsAnonymized,
                    x.BirthDate
                ))
                .ToListAsync(ct);
            if (patients.Count == 0)
                break;
            var ids = patients.Select(x => x.Id).ToArray();
            var activeIds = patients.Where(x => x.Active && !x.IsAnonymized).Select(x => x.Id).ToArray();
            var pageLinks = await db.Set<ExternalCustomerReference>()
                .AsNoTracking()
                .Where(x => ids.Contains(x.PatientId))
                .Select(x => new BirthdayLink(x.ClinicId, x.PatientId, x.ConnectionId, x.CustomerKey))
                .ToListAsync(ct);
            var linkedPatientIds = pageLinks.Select(x => x.PatientId).ToHashSet();
            var links = pageLinks
                .Where(x => x.ClinicId == clinicId && activeIds.Contains(x.PatientId))
                .ToList();
            BirthdaySourceSnapshot? snapshot = null;
            try
            {
                if (source is not null && links.Count > 0)
                    snapshot = await source.ReadAsync(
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
            }
            // A patient without an XD link signs with the clinic they last visited, not with whichever runs first,
            // unless that clinic sends no birthdays: the message is mandatory, so another clinic still sends it.
            var lastVisits = await db.Set<Appointment>()
                .AsNoTracking()
                .Where(x =>
                    x.OrganizationId == organizationId
                    && ids.Contains(x.PatientId)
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
            var preferences = await db.Set<CommunicationPreferences>()
                .AsNoTracking()
                .Where(x => x.OrganizationId == organizationId && ids.Contains(x.PatientId))
                .Select(x => new BirthdayConsent(x.PatientId, x.BirthdaySmsAllowed))
                .ToDictionaryAsync(x => x.PatientId, ct);
            var keys = ids.Select(id => BirthdaySchedule.Key(organizationId, id, window.Day.Year)).ToArray();
            var existingKeys = (
                await db.Set<OutboxMessage>()
                    .AsNoTracking()
                    .Where(x =>
                        x.OrganizationId == organizationId && x.Channel == "sms" && keys.Contains(x.EventKey)
                    )
                    .Select(x => x.EventKey)
                    .ToListAsync(ct)
            ).ToHashSet(StringComparer.Ordinal);
            foreach (var patient in patients)
            {
                if (!patient.Active)
                {
                    Count("Inativos");
                    continue;
                }
                BirthdayLink? link = null;
                DateOnly? birthday = patient.BirthDate;
                if (linkedPatientIds.Contains(patient.Id))
                {
                    link = links.FirstOrDefault(x =>
                        x.PatientId == patient.Id && x.ConnectionId == snapshot?.ConnectionId
                    );
                    if (link is null || snapshot is null || snapshot.ConnectionId == Guid.Empty)
                    {
                        Count("Ligação ou data XD indisponível neste gabinete");
                        continue;
                    }
                    birthday = snapshot
                        .Customers.FirstOrDefault(x =>
                            string.Equals(x.CustomerKey, link.CustomerKey, StringComparison.OrdinalIgnoreCase)
                        )
                        ?.BirthDate;
                }
                else if (
                    lastVisits.TryGetValue(patient.Id, out var lastClinic)
                    && lastClinic != clinicId
                    && sendingClinics.Contains(lastClinic)
                )
                {
                    Count("A cargo de outro gabinete");
                    continue;
                }
                if (birthday is null || birthday > window.Day)
                {
                    Count(link is null ? "Sem data válida na ficha" : "Sem data XD válida");
                    continue;
                }
                if (!BirthdaySchedule.Matches(birthday.Value, window.Day))
                {
                    Count("Aniversário noutro dia");
                    continue;
                }
                if (preferences.TryGetValue(patient.Id, out var choice) && !choice.BirthdaySmsAllowed)
                {
                    Count("Recusas");
                    continue;
                }
                var phone = AppointmentNotificationPlanner.InternationalPhone(patient.Phone);
                try
                {
                    phone = RecipientGuard.NormalizeRecipient("sms", phone ?? "");
                }
                catch (ArgumentException)
                {
                    Count("Sem telemóvel válido");
                    continue;
                }
                var key = BirthdaySchedule.Key(organizationId, patient.Id, window.Day.Year);
                if (existingKeys.Contains(key))
                {
                    Count("Já agendados neste ano");
                    continue;
                }
                var content = BirthdaySchedule.Content(patient.Name, clinic.Name);
                SmsEstimate estimate;
                try
                {
                    estimate = SmsSegmentEstimator.Estimate(content);
                }
                catch (DomainException)
                {
                    Count("Texto SMS incompatível");
                    continue;
                }
                var message = OutboxMessage.Create(
                    clinicId,
                    organizationId,
                    "sms",
                    phone,
                    patient.Name,
                    null,
                    content,
                    key,
                    BirthdaySchedule.MessageType,
                    notBefore: window.Noon,
                    purpose: "promotional",
                    segments: estimate.Segments,
                    birthdayPatientId: patient.Id,
                    birthdayConnectionId: link?.ConnectionId,
                    expiresAt: window.End,
                    createdAt: now
                );
                db.Set<OutboxMessage>().Add(message);
                try
                {
                    await db.SaveChangesAsync(ct);
                    existingKeys.Add(key);
                    queued++;
                    Count("Agendados");
                }
                catch (DbUpdateException ex)
                    when (ex.InnerException
                            is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }
                    )
                {
                    db.Entry(message).State = EntityState.Detached;
                    existingKeys.Add(key);
                    Count("Já agendados neste ano");
                }
            }
        }
        await Report(
            counts.Count == 0
                ? "Sem pacientes para verificar."
                : string.Join("; ", counts.Select(x => $"{x.Key}: {x.Value}"))
        );
        return queued;
    }
}
