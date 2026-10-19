using GabineteFlow.Application.Abstractions;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Infrastructure.Communications;

/// <summary>Sends due outbox messages, one attempt each:
/// rules re-checked at send time → SMS credits reserved → persistent recipient cooldown → one provider call.
/// Accepted keeps the credits; rejected or not attempted returns them; unknown keeps them until the provider is
/// asked (GetPartnerEvents) — never resent automatically (uSendit API spec, section 7).
/// Does nothing while <see cref="IDeliveryGate.SendingEnabled"/> is false and is only hosted when it is true.</summary>
public sealed class OutboxProcessorService(
    IServiceScopeFactory scopeFactory,
    IDeliveryGate gate,
    TimeProvider clock,
    IConfiguration configuration,
    ILogger<OutboxProcessorService> logger
) : BackgroundService
{
    private const int BatchSize = 10;
    private static readonly TimeSpan StaleProcessing = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan ReconcileEvery = TimeSpan.FromMinutes(5);

    private readonly TimeSpan pollInterval = TimeSpan.FromSeconds(
        int.TryParse(configuration["Communications:PollIntervalSeconds"], out var sec) && sec > 0 ? sec : 5
    );

    private sealed record Claimed(Guid Id, Guid OrganizationId);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var processed = await ProcessBatchAsync(stoppingToken) + await ReconcileAsync(stoppingToken);
                if (processed > 0)
                    continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // The loop survives a database outage; the error is logged, never hidden.
                logger.LogError(ex, "Outbox: ciclo de envio falhou.");
            }
            try
            {
                await Task.Delay(pollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public async Task<int> ProcessBatchAsync(CancellationToken ct)
    {
        if (!gate.SendingEnabled)
            return 0;
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<ApplicationDbContext>();
        var now = clock.GetUtcNow();

        // A crash between claim and result leaves "Processing": its outcome cannot be known, so it is reconciled.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE outbox_messages SET "Status" = {(int)OutboxMessageStatus.Unknown},
                "LastError" = 'Processamento interrompido; resultado por confirmar com o fornecedor.'
            WHERE "Status" = {(int)OutboxMessageStatus.Processing} AND "NextAttemptAt" < {now - StaleProcessing}
            """, ct);

        // Claim atomically: concurrent instances skip each other's rows (FOR UPDATE SKIP LOCKED).
        var claimed = await db.Database.SqlQuery<Claimed>($"""
            UPDATE outbox_messages SET "Status" = {(int)OutboxMessageStatus.Processing}, "NextAttemptAt" = {now}
            WHERE "Id" IN (
                SELECT "Id" FROM outbox_messages
                WHERE "Status" = {(int)OutboxMessageStatus.Pending} AND "NextAttemptAt" <= {now}
                ORDER BY "NextAttemptAt" LIMIT {BatchSize}
                FOR UPDATE SKIP LOCKED)
            RETURNING "Id", "OrganizationId"
            """).ToListAsync(ct);

        foreach (var item in claimed)
            await DispatchAsync(services, item, ct);
        return claimed.Count;
    }

    public async Task<int> ReconcileAsync(CancellationToken ct)
    {
        if (!gate.SendingEnabled)
            return 0;
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<ApplicationDbContext>();
        var now = clock.GetUtcNow();
        var due = await db.OutboxMessages.AsNoTracking()
            .Where(x => x.Status == OutboxMessageStatus.Unknown && x.Channel == "sms" && x.NextAttemptAt <= now - ReconcileEvery)
            .OrderBy(x => x.NextAttemptAt).Take(BatchSize)
            .Select(x => new Claimed(x.Id, x.OrganizationId))
            .ToListAsync(ct);
        foreach (var item in due)
        {
            using var tenant = services.GetRequiredService<TenantDataScope>().BeginOrganization(item.OrganizationId);
            db.ChangeTracker.Clear();
            var message = await db.OutboxMessages.SingleAsync(x => x.Id == item.Id, ct);
            var result = await services.GetRequiredService<ISmsGateway>().ReconcileAsync(message.Id, ct);
            var credits = services.GetRequiredService<ISmsCredits>();
            switch (result.Outcome)
            {
                case DeliveryOutcome.Accepted:
                    message.MarkAccepted(result.MessageId, clock.GetUtcNow());
                    break;
                case DeliveryOutcome.Rejected:
                    message.MarkRejected("O fornecedor não tem registo do envio.");
                    await credits.RefundAsync(message.OrganizationId, message.Id, "SMS não agendado pelo fornecedor", ct);
                    break;
                default:
                    message.AwaitReconciliation(clock.GetUtcNow());
                    break;
            }
            await db.SaveChangesAsync(ct);
        }
        return due.Count;
    }

    private async Task DispatchAsync(IServiceProvider services, Claimed item, CancellationToken ct)
    {
        var db = services.GetRequiredService<ApplicationDbContext>();
        // Every read and write of this message happens inside its organization (EF filters + RLS).
        using var tenant = services.GetRequiredService<TenantDataScope>().BeginOrganization(item.OrganizationId);
        db.ChangeTracker.Clear();
        var message = await db.OutboxMessages.SingleAsync(x => x.Id == item.Id, ct);
        var credits = services.GetRequiredService<ISmsCredits>();
        try
        {
            var context = await ResolveAsync(services, db, message, clock.GetUtcNow(), ct);
            if (context.Denied == "quiet_hours")
            {
                message.Postpone(clock.GetUtcNow().AddMinutes(30));
                return;
            }
            if (context.Denied is { } denied)
            {
                message.MarkRejected("Não enviado: " + denied);
                return;
            }

            var sms = message.Channel == "sms";
            var reserved = 0;
            if (sms)
            {
                var segments = SmsSegmentEstimator.Estimate(message.Content).Segments;
                reserved = Pricing.Credits(message.Recipient.TrimStart('+'), segments);
                if (!await credits.TryReserveAsync(message.OrganizationId, message.Id, reserved, ct))
                {
                    // Nothing left: waits for credits, with backoff, until MaxAttempts.
                    message.MarkFailed("Créditos SMS insuficientes.", clock.GetUtcNow());
                    return;
                }
            }

            if (!await services.GetRequiredService<IRecipientCooldown>()
                    .TryReserveAsync(message.OrganizationId, message.Channel, message.Recipient, message.EventKey, null, ct))
            {
                // Nothing left. Either the minimum interval since this recipient's last message has not passed
                // (a later attempt succeeds) or this event was already reserved (every attempt fails until
                // MaxAttempts). The reservation cannot tell them apart; both are free and never send twice.
                // The reservation is kept for the next attempt and returned only when the message gives up.
                message.MarkFailed("Aguardar: mensagem recente para este destinatário ou evento já reservado.", clock.GetUtcNow());
                if (sms && message.Status == OutboxMessageStatus.Failed)
                    await credits.RefundAsync(message.OrganizationId, message.Id, "Bloqueado pelo intervalo entre mensagens", ct);
                return;
            }

            var result = sms
                ? await services.GetRequiredService<ISmsGateway>()
                    .SendAsync(new SmsSubmission(message.Id, message.Recipient, message.Content, context.SmsSender!), ct)
                : await services.GetRequiredService<IEmailGateway>()
                    .SendAsync(new EmailSubmission(message.Id, message.Recipient, message.RecipientName,
                        message.Subject ?? context.ClinicName, message.Content, context.ClinicName), ct);

            switch (result.Outcome)
            {
                case DeliveryOutcome.Accepted:
                    message.MarkAccepted(result.MessageId, clock.GetUtcNow());
                    if (sms)
                        await credits.SettleAsync(message.OrganizationId, message.Id, result.CreditsSpent ?? reserved, ct);
                    break;
                case DeliveryOutcome.Unknown:
                    message.MarkUnknown("Resultado desconhecido (" + result.ErrorCode + "); a confirmar com o fornecedor.");
                    break;
                default:
                    message.MarkRejected("Não enviado (" + result.ErrorCode + ").");
                    if (sms)
                        await credits.RefundAsync(message.OrganizationId, message.Id, "SMS não enviado: " + result.ErrorCode, ct);
                    break;
            }
        }
        finally
        {
            await db.SaveChangesAsync(CancellationToken.None);
            logger.LogInformation("Outbox: mensagem {Id} ({Channel}) → {Status}.", message.Id, message.Channel, message.Status);
        }
    }

    private SmsPricing Pricing => new(
        int.TryParse(configuration["USendit:CreditsPerSegmentPortugal"], out var pt) && pt > 0 ? pt : 1,
        int.TryParse(configuration["USendit:CreditsPerSegmentInternational"], out var intl) && intl > 0 ? intl : 4);

    private sealed record DispatchContext(string? Denied, string ClinicName, string? SmsSender);

    /// <summary>Rules again at send time: a reminder planned days ago must respect today's settings,
    /// preferences, licence and appointment state.</summary>
    private static async Task<DispatchContext> ResolveAsync(IServiceProvider services, ApplicationDbContext db,
        OutboxMessage message, DateTimeOffset now, CancellationToken ct)
    {
        var clinic = await db.Clinics.AsNoTracking().Where(x => x.Id == message.ClinicId)
            .Select(x => new { x.Name, x.TimeZone }).SingleAsync(ct);
        var settings = await db.CommunicationSettings.AsNoTracking().SingleOrDefaultAsync(x => x.ClinicId == message.ClinicId, ct);
        var channel = message.Channel == "sms" ? CommunicationChannel.Sms : CommunicationChannel.Email;
        DispatchContext Deny(string code) => new(code, clinic.Name, settings?.SmsSender);
        if (settings is null)
            return Deny("comunicações não configuradas");
        if (channel == CommunicationChannel.Sms && settings.SmsSender is null)
            return Deny("remetente SMS não configurado");

        var licensed = services.GetService<IOrganizationModules>() is { } modules
            && await modules.HasModuleAsync(message.OrganizationId, "Communications", ct);
        var preferences = new RecipientPreferences(false, new(true, false), new(true, false));
        if (message.AppointmentId is { } appointmentId)
        {
            var appointment = await db.Appointments.AsNoTracking().Where(x => x.Id == appointmentId)
                .Select(x => new { x.PatientId, x.Status }).SingleOrDefaultAsync(ct);
            if (appointment is null)
                return Deny("consulta inexistente");
            if (appointment.Status == AppointmentStatus.Cancelled && message.MessageType != AppointmentNotificationPlanner.Cancellation)
                return Deny("consulta cancelada");
            var patient = await db.Patients.AsNoTracking()
                .Where(x => x.OrganizationId == message.OrganizationId && x.Id == appointment.PatientId)
                .Select(x => new { x.Active, x.TransactionalSmsAllowed, x.TransactionalEmailAllowed, x.PromotionalSmsConsent, x.PromotionalEmailConsent })
                .SingleOrDefaultAsync(ct);
            if (patient is null)
                return Deny("paciente inexistente");
            preferences = new RecipientPreferences(!patient.Active,
                new(patient.TransactionalSmsAllowed, patient.PromotionalSmsConsent),
                new(patient.TransactionalEmailAllowed, patient.PromotionalEmailConsent));
        }

        var decision = CommunicationPolicy.Evaluate(new CommunicationPolicyContext(
            channel,
            message.Purpose == "promotional" ? CommunicationPurpose.Promotional : CommunicationPurpose.Transactional,
            SendingEnabled: true,
            OrganizationEnabled: true,
            licensed, licensed, licensed,
            Authorized: true,
            settings.ChannelEnabled(channel),
            HasRecipient: !string.IsNullOrWhiteSpace(message.Recipient),
            preferences,
            TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(clinic.TimeZone)).DateTime),
            message.Purpose == "promotional" ? settings.QuietHours : null));
        return decision.Allowed ? new(null, clinic.Name, settings.SmsSender) : Deny(decision.Code);
    }
}
