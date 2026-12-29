using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Communications;

/// <summary>Dashboard of one clinic. Every figure comes from the database: a clinic without patients sees nulls,
/// and a database failure surfaces as an error instead of a page of zeros.</summary>
internal sealed class CommunicationsService(
    ICommunicationsDatabase database,
    IDeliveryGate gate,
    ISmsCredits? credits = null,
    DeliveryConfiguration? delivery = null,
    SmsAccountConfiguration? accountConfiguration = null,
    ISmsAccountSource? accountSource = null,
    IEmailAccountSource? emailAccountSource = null,
    ILogger<CommunicationsService>? logger = null,
    SmsBalanceRefresh? balanceRefresh = null,
    TimeProvider? clock = null
) : ICommunicationsService
{
    private DbContext Db => database.Context;
    private DateTimeOffset UtcNow => (clock ?? TimeProvider.System).GetUtcNow();

    public async Task<CommunicationsSummaryDto> GetSummaryAsync(Guid clinicId, CancellationToken ct)
    {
        var orgId = await OrganizationAsync(clinicId, ct);
        var patients = Db.Set<Patient>().Where(p => p.OrganizationId == orgId);
        var totalPatients = await patients.CountAsync(ct);
        var patientsWithPhone = await patients.CountAsync(p => p.Phone != null && p.Phone != "", ct);
        var patientsWithEmail = await patients.CountAsync(p => p.Email != null && p.Email != "", ct);

        var byStatus = await Db.Set<Appointment>()
            .Where(a => a.OrganizationId == orgId && a.ClinicId == clinicId)
            .GroupBy(a => a.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Status, x => x.Count, ct);

        int Count(AppointmentStatus status)
        {
            return byStatus.GetValueOrDefault(status);
        }

        var completed = Count(AppointmentStatus.Completed);
        var noShow = Count(AppointmentStatus.NoShow);
        decimal? attendanceRate =
            completed + noShow > 0 ? Math.Round((decimal)completed / (completed + noShow) * 100, 1) : null;

        var clinic = await Db.Set<Clinic>()
            .Where(c => c.Id == clinicId)
            .Select(c => new { c.Name, c.TimeZone })
            .SingleAsync(ct);
        var (smsSentMonth, emailsSentMonth) = await CountSentThisMonthAsync(
            orgId,
            clinicId,
            clinic.TimeZone,
            ct
        );
        var preview = await LoadPreviewAsync(clinicId, clinic.Name, patients, ct);
        var (accountSettings, smsWarning) = await LoadSmsAccountAsync(orgId, ct);
        var emailAccount = await LoadEmailAccountAsync(orgId, ct);
        using var account = accountConfiguration?.Begin(
            EmailAccountSettings.Merge(accountSettings, EmailOverlay(emailAccount))
        );
        var sendingEnabled = gate.SendingEnabled;
        var balance = await ReadSmsBalanceAsync(orgId, accountSettings, ct);

        return new CommunicationsSummaryDto(
            clinicId,
            clinic.Name,
            totalPatients,
            patientsWithPhone,
            patientsWithEmail,
            byStatus.Values.Sum(),
            completed,
            noShow,
            Count(AppointmentStatus.Confirmed),
            Count(AppointmentStatus.Scheduled),
            attendanceRate,
            sendingEnabled,
            (delivery?.Mode ?? (sendingEnabled ? DeliveryMode.Live : DeliveryMode.Off)).ToString(),
            smsSentMonth,
            emailsSentMonth,
            balance.SmsCreditsAvailable,
            // No verified provider plafond is available; zero would falsely claim a known value.
            null,
            preview,
            delivery is null ? null : [Status(delivery.Sms, smsWarning), Status(delivery.Email)],
            accountConfiguration is { ProviderBalance: true },
            balance.SmsBalanceReadAt,
            balance.SmsBalanceCheckedAt,
            balance.SmsBalanceStatus,
            balance.SmsBalanceMessage,
            balance.RefreshInProgress,
            balance.NextRefreshAt
        );
    }

    public async Task<SmsBalanceView> RefreshSmsBalanceAsync(Guid clinicId, CancellationToken ct)
    {
        var orgId = await OrganizationAsync(clinicId, ct);
        if (balanceRefresh is null || accountConfiguration is not { ProviderBalance: true })
        {
            var (settings, _) = await LoadSmsAccountAsync(orgId, ct);
            return await ReadSmsBalanceAsync(orgId, settings, ct);
        }

        var (balance, deferred) = await balanceRefresh.RefreshAsync(orgId, ct);
        return balance with { RefreshDeferred = deferred };
    }

    public async Task<SmsBalanceView> GetSmsBalanceAsync(Guid clinicId, CancellationToken ct)
    {
        var orgId = await OrganizationAsync(clinicId, ct);
        var (settings, _) = await LoadSmsAccountAsync(orgId, ct);
        return await ReadSmsBalanceAsync(orgId, settings, ct);
    }

    private async Task<CommunicationsPreviewContextDto> LoadPreviewAsync(
        Guid clinicId,
        string clinicName,
        IQueryable<Patient> patients,
        CancellationToken ct
    )
    {
        var samplePatient = await patients
            .Where(p => p.Phone != null && p.Phone != "")
            .OrderBy(p => p.Name)
            .Select(p => new
            {
                p.Name,
                p.Email,
                p.Phone,
            })
            .FirstOrDefaultAsync(ct);
        var sampleService = await Db.Set<Service>()
            .Where(s => s.ClinicId == clinicId)
            .OrderBy(s => s.Name)
            .Select(s => s.Name)
            .FirstOrDefaultAsync(ct);
        var samplePractitioner = await Db.Set<Practitioner>()
            .Where(p => p.ClinicId == clinicId)
            .OrderBy(p => p.Name)
            .Select(p => p.Name)
            .FirstOrDefaultAsync(ct);

        return new CommunicationsPreviewContextDto(
            samplePatient?.Name,
            string.IsNullOrWhiteSpace(samplePatient?.Email) ? null : samplePatient.Email,
            samplePatient?.Phone,
            sampleService,
            samplePractitioner,
            clinicName
        );
    }

    private async Task<(int Sms, int Email)> CountSentThisMonthAsync(
        Guid orgId,
        Guid clinicId,
        string timeZone,
        CancellationToken ct
    )
    {
        // "This month" is the month the clinic sees, not a UTC boundary.
        var startOfMonth = StartOfMonth(UtcNow, timeZone);
        // Sent = accepted by the provider; a delivery report may later confirm it as delivered.
        var sent = Db.Set<OutboxMessage>()
            .Where(m =>
                m.OrganizationId == orgId
                && m.ClinicId == clinicId
                && (m.Status == OutboxMessageStatus.Accepted || m.Status == OutboxMessageStatus.Delivered)
                && (m.AcceptedAt ?? m.DeliveredAt) >= startOfMonth
            );
        return (
            await sent.CountAsync(m => m.Channel == "sms", ct),
            await sent.CountAsync(m => m.Channel == "email", ct)
        );
    }

    public async Task<CommunicationsHealthDto> GetHealthAsync(Guid clinicId, CancellationToken ct)
    {
        var orgId = await OrganizationAsync(clinicId, ct);
        var (accountSettings, smsWarning) = await LoadSmsAccountAsync(orgId, ct);
        var emailAccount = await LoadEmailAccountAsync(orgId, ct);
        using var account = accountConfiguration?.Begin(
            EmailAccountSettings.Merge(accountSettings, EmailOverlay(emailAccount))
        );
        var now = UtcNow;
        var (overdue, unknown, failed, failures) = await ReadOutboxHealthAsync(orgId, clinicId, now, ct);
        var balance = await ReadSmsBalanceAsync(orgId, accountSettings, ct);
        var threshold = int.TryParse(
            accountConfiguration?["Communications:LowSmsCredits"],
            out var configured
        )
            ? configured
            : DefaultLowCredits;

        var warnings = new List<string>();
        if (smsWarning is not null)
        {
            warnings.Add(smsWarning);
        }

        AddSmsBalanceWarnings(warnings, balance, threshold, now);
        if (overdue > 0)
        {
            warnings.Add($"{overdue} mensagens estão atrasadas: o envio pode estar parado.");
        }

        if (unknown > 0)
        {
            warnings.Add($"{unknown} mensagens aguardam confirmação do fornecedor.");
        }

        if (failed > 0)
        {
            warnings.Add($"{failed} mensagens falharam nas últimas 24 horas: avise estes pacientes à mão.");
        }

        if (
            delivery?.Mode == DeliveryMode.Live
            && accountConfiguration?["Communications:RestrictRecipients"] != "false"
        )
        {
            warnings.Add("Só os números de teste autorizados recebem SMS: os pacientes não estão a receber.");
        }

        return new CommunicationsHealthDto(
            (delivery?.Mode ?? DeliveryMode.Off).ToString(),
            gate.SendingEnabled,
            balance.SmsCreditsAvailable,
            balance.SmsBalanceReadAt,
            threshold,
            overdue,
            unknown,
            failed,
            failures,
            warnings
        );
    }

    private async Task<(
        int Overdue,
        int Unknown,
        int Failed,
        List<CommunicationFailureCount> Failures
    )> ReadOutboxHealthAsync(Guid orgId, Guid clinicId, DateTimeOffset now, CancellationToken ct)
    {
        var messages = Db.Set<OutboxMessage>()
            .Where(m => m.OrganizationId == orgId && m.ClinicId == clinicId);
        var overdueBefore = now - OverdueAfter;
        var overdue = await messages.CountAsync(
            m =>
                m.Status == OutboxMessageStatus.Pending
                && (
                    m.NextAttemptAt < overdueBefore
                    || (
                        m.AttemptCount > 0
                        && m.Channel == "sms"
                        && (
                            m.MessageType == AppointmentNotificationPlanner.Reminder
                            || m.MessageType == BirthdaySchedule.MessageType
                        )
                    )
                ),
            ct
        );
        var unknown = await messages.CountAsync(
            m => m.Status == OutboxMessageStatus.Unknown && m.OperatorClosedAt == null,
            ct
        );
        var since = now.AddHours(-24);
        var failureRows = await messages
            .Where(m => m.Status == OutboxMessageStatus.Failed && m.FailedAt >= since)
            .GroupBy(m => m.LastError ?? "Motivo não registado")
            .Select(g => new { Reason = g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count)
            .Take(5)
            .ToListAsync(ct);
        var failures = failureRows.Select(x => new CommunicationFailureCount(x.Reason, x.Count)).ToList();
        var failed = await messages.CountAsync(
            m => m.Status == OutboxMessageStatus.Failed && m.FailedAt >= since,
            ct
        );
        return (overdue, unknown, failed, failures);
    }

    private async Task<SmsBalanceView> ReadSmsBalanceAsync(
        Guid orgId,
        IReadOnlyDictionary<string, string?>? accountSettings,
        CancellationToken ct
    )
    {
        if (accountConfiguration is { ProviderBalance: true })
        {
            return balanceRefresh is null
                ? SmsBalanceRefresh.View(null, null, null, null)
                : await balanceRefresh.CurrentAsync(
                    Db,
                    orgId,
                    accountSettings?.GetValueOrDefault(ISmsAccountSource.AccountRevisionKey),
                    ct
                );
        }

        return SmsBalanceRefresh.View(
            credits is null ? null : await credits.BalanceAsync(orgId, ct),
            null,
            null,
            null
        );
    }

    private void AddSmsBalanceWarnings(
        List<string> warnings,
        SmsBalanceView balance,
        int threshold,
        DateTimeOffset now
    )
    {
        if (delivery?.Sms.Ready != true)
        {
            return;
        }

        if (balance.SmsCreditsAvailable <= 0)
        {
            warnings.Add("O saldo de SMS acabou: os lembretes e aniversários vão falhar até carregar.");
        }
        else if (balance.SmsCreditsAvailable <= threshold)
        {
            warnings.Add($"Saldo de SMS baixo: restam {balance.SmsCreditsAvailable} créditos.");
        }

        if (
            accountConfiguration is { ProviderBalance: true }
            && (balance.SmsBalanceReadAt is null || balance.SmsBalanceReadAt < now - StaleBalanceAfter)
        )
        {
            warnings.Add(
                balance.SmsBalanceReadAt is null
                    ? "Ainda não foi possível ler o saldo de SMS na uSendit."
                    : "Não foi possível atualizar o saldo de SMS: o valor mostrado pode estar desatualizado."
            );
        }
    }

    private async Task<(IReadOnlyDictionary<string, string?>? Settings, string? Warning)> LoadSmsAccountAsync(
        Guid orgId,
        CancellationToken ct
    )
    {
        if (accountSource is null)
        {
            return (null, null);
        }

        try
        {
            return (await accountSource.LoadAsync(orgId, ct), null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var (errorType, errorCode) = OutboxProcessor.DescribeFailure(ex);
            logger?.LogError(
                "Comunicações: conta SMS da organização {OrganizationId} ilegível ({ErrorType}, {ErrorCode}).",
                orgId,
                errorType,
                errorCode
            );
            // Blank the platform credentials while preserving the independent email mode.
            return (SmsAccountConfiguration.BlankCredentials, "Conta SMS guardada ilegível.");
        }
    }

    // A stored Resend account that cannot be read must never fall back to the platform credentials:
    // the overlay blanks the Resend keys so the email channel reports itself not ready.
    private async Task<EmailAccount?> LoadEmailAccountAsync(Guid orgId, CancellationToken ct)
    {
        if (emailAccountSource is null)
        {
            return null;
        }

        try
        {
            return await emailAccountSource.LoadAsync(orgId, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return new EmailAccount("", "", null, null, null, null);
        }
    }

    private IReadOnlyDictionary<string, string?> EmailOverlay(EmailAccount? emailAccount)
    {
        return EmailAccountSettings.For(
            emailAccount,
            accountConfiguration?.Baseline["Communications:Delivery:Mode"]
        );
    }

    private const int DefaultLowCredits = 100;
    private static readonly TimeSpan OverdueAfter = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan StaleBalanceAfter = TimeSpan.FromHours(3);

    private static DeliveryChannelStatus Status(ChannelReadiness channel, string? warning = null)
    {
        return new DeliveryChannelStatus(
            channel.Channel,
            channel.Ready,
            warning is null ? channel.Missing : [warning]
        );
    }

    // First instant of the clinic's current month, in UTC, with the offset that applied on that day.
    private static DateTimeOffset StartOfMonth(DateTimeOffset now, string timeZone)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        var local = TimeZoneInfo.ConvertTime(now, zone);
        return Domain.Rules.LocalDayStartUtc(new DateOnly(local.Year, local.Month, 1), zone);
    }

    public async Task<IReadOnlyList<CommunicationLogDto>> GetLogsAsync(Guid clinicId, CancellationToken ct)
    {
        var orgId = await OrganizationAsync(clinicId, ct);
        return await Db.Set<OutboxMessage>()
            .Where(m => m.OrganizationId == orgId && m.ClinicId == clinicId)
            .OrderByDescending(m => m.CreatedAt)
            .Take(50)
            .Select(m => new CommunicationLogDto(
                m.Id,
                m.DeliveredAt ?? m.AcceptedAt ?? m.CreatedAt,
                m.Recipient.StartsWith(ErasedRecipient.Prefix)
                    ? ErasedRecipient.DisplayName
                    : m.RecipientName ?? m.Recipient,
                m.Recipient.StartsWith(ErasedRecipient.Prefix) ? "" : m.Recipient,
                m.Channel,
                m.MessageType,
                m.Status.ToString()
            ))
            .ToListAsync(ct);
    }

    private async Task<Guid> OrganizationAsync(Guid clinicId, CancellationToken ct)
    {
        return await Db.Set<ClinicOrganization>()
                .Where(c => c.ClinicId == clinicId)
                .Select(c => (Guid?)c.OrganizationId)
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
    }
}
