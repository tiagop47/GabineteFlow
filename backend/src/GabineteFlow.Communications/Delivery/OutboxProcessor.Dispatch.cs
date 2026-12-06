using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Communications;

/// <summary>Per-message dispatch pipeline: account loading, expiry, context resolution, safeguards,
/// atomic quota/credit/cooldown reservations, and the single provider call.</summary>
internal sealed partial class OutboxProcessor
{
    private async Task DispatchAsync(IServiceProvider services, Claimed item, CancellationToken ct)
    {
        var db = services.GetRequiredService<ICommunicationsDatabase>().Context;
        var attempt = await LoadDispatchAttemptAsync(services, db, item);
        var message = attempt.Message;
        var attempted = false;
        try
        {
            ct.ThrowIfCancellationRequested();
            var accountLoad = await LoadAccountOverlayAsync(services, item, attempt, ct);
            if (!accountLoad.Loaded)
                return;
            using var account = (configuration as SmsAccountConfiguration)?.Begin(accountLoad.Overlay);

            if (RejectExpiredMessage(attempt))
                return;
            var context = await ResolveSendContextAsync(services, db, attempt, accountLoad.UnreadyReason, ct);
            if (context is null)
                return;
            if (!await CheckRecipientAndProviderAsync(attempt, context, ct))
                return;

            var sms = message.Channel == "sms";
            var reserved = await ReserveQuotaAndCreditsAsync(attempt, context, sms, ct);
            if (reserved is null)
                return;
            if (!await ReserveCooldownAsync(attempt, context, ct))
                return;
            if (!await PrepareProviderRequestAsync(db, item, attempt, context, ct))
                return;

            // From here the request may have arrived, even when the call throws.
            attempted = true;
            var result = await SendToProviderAsync(services, message, context, sms);
            await ApplyOutcomeAsync(attempt, context, result, sms, reserved.Value);
        }
        catch (Exception ex) when (!attempted)
        {
            HandleBeforeSendFailure(attempt, ex, ct);
        }
        catch (Exception ex)
        {
            HandleAfterSendFailure(message, ex);
        }
        finally
        {
            await CompleteDispatchAsync(db, item, attempt, attempted);
        }
    }

    private static async Task<DispatchAttempt> LoadDispatchAttemptAsync(
        IServiceProvider services,
        DbContext db,
        Claimed item
    )
    {
        db.ChangeTracker.Clear();
        // Even after cancellation, load the claim so dispatch can return it to Pending.
        var message = await db.Set<OutboxMessage>()
            .SingleAsync(
                x => x.Id == item.Id && x.OrganizationId == item.OrganizationId,
                CancellationToken.None
            );
        return new DispatchAttempt(
            message,
            services.GetRequiredService<ISmsCredits>(),
            services.GetRequiredService<IRecipientCooldown>(),
            services.GetRequiredService<ISendSafeguards>()
        );
    }

    private sealed class DispatchAttempt(
        OutboxMessage message,
        ISmsCredits credits,
        IRecipientCooldown cooldown,
        ISendSafeguards safeguards
    )
    {
        public OutboxMessage Message { get; } = message;
        public ISmsCredits Credits { get; } = credits;
        public IRecipientCooldown Cooldown { get; } = cooldown;
        public ISendSafeguards Safeguards { get; } = safeguards;
        public bool CooldownReserved { get; set; }
        public bool ReleaseCooldownOnCommit { get; set; }
        public bool ProviderNotReached { get; set; }
        public string? RefundReason { get; private set; }

        public void SetSmsRefundReason(string reason)
        {
            if (Message.Channel == "sms")
                RefundReason = reason;
        }
    }

    private sealed record AccountLoadResult(
        bool Loaded,
        IReadOnlyDictionary<string, string?>? Overlay,
        string? UnreadyReason = null
    );

    private Task<AccountLoadResult> LoadAccountOverlayAsync(
        IServiceProvider services,
        Claimed item,
        DispatchAttempt attempt,
        CancellationToken ct
    ) =>
        // Resolve only the account for this channel. SMS mode must never affect queued email.
        attempt.Message.Channel == "sms"
            ? LoadSmsAccountOverlayAsync(services, item, attempt, ct)
            : LoadEmailAccountOverlayAsync(services, item, attempt.Message, ct);

    private async Task<AccountLoadResult> LoadSmsAccountOverlayAsync(
        IServiceProvider services,
        Claimed item,
        DispatchAttempt attempt,
        CancellationToken ct
    )
    {
        if (services.GetService<ISmsAccountSource>() is not { } accountSource)
            return new(true, null);
        try
        {
            return new(true, await accountSource.LoadAsync(item.OrganizationId, ct));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var (errorType, errorCode) = DescribeFailure(ex);
            logger.LogError(
                "Outbox: conta SMS ilegível para mensagem {Id} ({ErrorType}, {ErrorCode}).",
                attempt.Message.Id,
                errorType,
                errorCode
            );
            // Mandatory SMS retry up to their deadline instead of burning the bounded 5-attempt budget.
            if (HasMandatorySmsDeadline(attempt.Message))
                return new(
                    true,
                    SmsAccountConfiguration.BlankCredentials,
                    "Conta SMS da organização ilegível; nova tentativa automática."
                );

            attempt.Message.MarkFailed(
                "Conta SMS da organização ilegível; envio de SMS bloqueado.",
                clock.GetUtcNow()
            );
            if (attempt.Message.Status == OutboxMessageStatus.Failed)
                attempt.SetSmsRefundReason("Conta SMS da organização ilegível");
            return new(false, SmsAccountConfiguration.BlankCredentials);
        }
    }

    private async Task<AccountLoadResult> LoadEmailAccountOverlayAsync(
        IServiceProvider services,
        Claimed item,
        OutboxMessage message,
        CancellationToken ct
    )
    {
        // Without a stored email account, only pin the mode and keep the platform Resend settings.
        EmailAccount? emailAccount = null;
        if (
            services.GetService<IEmailAccountSource>() is { } emailAccountSource
            && item.OrganizationId != Guid.Empty
        )
        {
            try
            {
                emailAccount = await emailAccountSource.LoadAsync(item.OrganizationId, ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                message.MarkFailed(
                    "Conta Resend da organização ilegível; envio de email bloqueado.",
                    clock.GetUtcNow()
                );
                return new(false, null);
            }
        }
        var platformMode = (configuration as SmsAccountConfiguration)?.Baseline[
            "Communications:Delivery:Mode"
        ];
        return new(true, EmailAccountSettings.For(emailAccount, platformMode));
    }

    private bool RejectExpiredMessage(DispatchAttempt attempt)
    {
        var message = attempt.Message;
        if (message.ExpiresAt is { } expires && expires <= clock.GetUtcNow())
        {
            message.MarkRejected("Não enviado: o dia do aniversário terminou.", clock.GetUtcNow());
            attempt.SetSmsRefundReason("SMS de aniversário expirado");
            return true;
        }
        return false;
    }

    private async Task<DispatchContext?> ResolveSendContextAsync(
        IServiceProvider services,
        DbContext db,
        DispatchAttempt attempt,
        string? unreadyReason,
        CancellationToken ct
    )
    {
        var message = attempt.Message;
        var channelReady = unreadyReason is null && gate.ChannelReady(message.Channel);
        if (!channelReady && !HasMandatorySmsDeadline(message))
        {
            // The channel lost a setting after this message was planned: it waits, nothing is attempted.
            message.Postpone(clock.GetUtcNow().AddMinutes(15));
            message.Note("Canal por configurar; ver o estado dos envios em Comunicações.");
            return null;
        }

        var context = await ResolveAsync(services, db, message, clock.GetUtcNow(), channelReady, ct);
        if (context.Denied == "quiet_hours")
        {
            message.Postpone(clock.GetUtcNow().AddMinutes(30));
            return null;
        }
        if (context.Denied is { } denied)
        {
            var error = "Não enviado: " + denied;
            if (context.DenialKind == DispatchDenialKind.FailedBeforeRetry)
                message.FailBeforeRetry(error, clock.GetUtcNow());
            else
                message.MarkRejected(error, clock.GetUtcNow());
            // A retry may hold the reservation of an earlier attempt that never reached the provider.
            attempt.SetSmsRefundReason("SMS não enviado: " + denied);
            return null;
        }
        var retryReason = channelReady
            ? context.RetryReason
            : unreadyReason ?? "Canal por configurar; ver o estado dos envios em Comunicações.";
        if (retryReason is not null)
        {
            ScheduleProvenRetry(attempt, context, retryReason);
            return null;
        }
        if (context.RetryDeadline is { } retryDeadline && message.AttemptCount > 0)
        {
            var now = clock.GetUtcNow();
            if (now >= retryDeadline || WithinSendingWindow(now, context.TimeZone) != now)
            {
                Postpone(attempt, context, now);
                return null;
            }
        }

        // Before every check on the recipient: the allowed list and the cooldown judge the current contact.
        if (context.CurrentRecipient is { } currentRecipient)
            message.RedirectTo(currentRecipient);

        return context;
    }

    private void ScheduleProvenRetry(DispatchAttempt attempt, DispatchContext context, string reason)
    {
        var message = attempt.Message;
        MarkNotAttempted(message, reason, clock.GetUtcNow(), context.RetryDeadline, context.TimeZone);
        if (message.Status == OutboxMessageStatus.Failed)
            attempt.SetSmsRefundReason("SMS sem horário útil para nova tentativa");
    }

    private void Postpone(DispatchAttempt attempt, DispatchContext context, DateTimeOffset next)
    {
        var message = attempt.Message;
        if ((context.RetryDeadline ?? message.ExpiresAt) is not { } deadline)
        {
            message.Postpone(next);
            return;
        }
        if (context.RetryDeadline is not null)
            next = WithinSendingWindow(next, context.TimeZone);
        if (next < deadline)
            message.Postpone(next);
        else
        {
            message.FailBeforeRetry(RetryDeadlinePassed, clock.GetUtcNow());
            attempt.SetSmsRefundReason("SMS sem horário útil para nova tentativa");
        }
    }

    private async Task<bool> CheckRecipientAndProviderAsync(
        DispatchAttempt attempt,
        DispatchContext context,
        CancellationToken ct
    )
    {
        var message = attempt.Message;
        if (!attempt.Safeguards.RecipientAllowed(message.Channel, message.Recipient))
        {
            // A prior attempt may have kept a wallet reservation for this message.
            message.MarkRejected(
                "Não enviado: destinatário fora da lista de destinatários permitidos.",
                clock.GetUtcNow()
            );
            attempt.SetSmsRefundReason("Destinatário fora da lista permitida");
            return false;
        }
        if (await attempt.Safeguards.BlockedUntilAsync(message.Channel, ct) is { } blockedUntil)
        {
            // The provider failed repeatedly: wait without counting an attempt.
            Postpone(attempt, context, blockedUntil);
            return false;
        }
        return true;
    }

    private async Task<int?> ReserveQuotaAndCreditsAsync(
        DispatchAttempt attempt,
        DispatchContext context,
        bool sms,
        CancellationToken ct
    )
    {
        var message = attempt.Message;
        if (sms && ConfirmedPricing is null)
        {
            // Confirmed account pricing is required to check the SMS budget.
            message.MarkRejected(
                "Não enviado: preço por segmento SMS não confirmado (USendit:CreditsPerSegment…).",
                clock.GetUtcNow()
            );
            attempt.SetSmsRefundReason("Preço por segmento SMS não confirmado");
            return null;
        }
        var reserved = sms
            ? ConfirmedPricing!.Credits(
                message.Recipient.TrimStart('+'),
                SmsSegmentEstimator.Estimate(message.Content).Segments
            )
            : 0;
        var quotaUnits = sms ? reserved : 1;
        if (
            !await attempt.Safeguards.TryConsumeQuotaAsync(
                message.OrganizationId,
                message.Id,
                message.Channel,
                quotaUnits,
                ct
            )
        )
        {
            // Defer to the next UTC day within the sending window, without counting an attempt.
            Postpone(attempt, context, AfterDailyLimit(clock.GetUtcNow(), context.TimeZone));
            if (message.Status == OutboxMessageStatus.Pending)
                message.Note("Limite diário de envios atingido; adiada para amanhã.");
            return null;
        }
        if (sms && configuration is not SmsAccountConfiguration { ProviderBalance: true })
        {
            if (!await attempt.Credits.TryReserveAsync(message.OrganizationId, message.Id, reserved, ct))
            {
                // D3: an exhausted balance is terminal; reception sees the failed message.
                message.MarkRejected(
                    "Créditos SMS insuficientes; avisar o paciente à mão.",
                    clock.GetUtcNow()
                );
                return null;
            }
        }
        return reserved;
    }

    private async Task<bool> ReserveCooldownAsync(
        DispatchAttempt attempt,
        DispatchContext context,
        CancellationToken ct
    )
    {
        var message = attempt.Message;
        // The reservation may commit before reporting an error, so allow cleanup from this point.
        attempt.CooldownReserved = true;
        var clientId = context.PatientId?.ToString("N");
        var reservation = attempt.Cooldown is RecipientGuard guard
            ? await guard.ReserveMessageAsync(message, clientId, ct)
            : await attempt.Cooldown.ReserveAsync(
                message.OrganizationId,
                message.Channel,
                message.Recipient,
                message.EventKey,
                clientId,
                ct
            );
        // A definite refusal leaves nothing of ours to release.
        attempt.CooldownReserved = reservation.Acquired;
        if (!attempt.CooldownReserved)
        {
            if (context.RetryDeadline is not null && reservation.IntervalRemaining is { } interval)
            {
                Postpone(attempt, context, clock.GetUtcNow() + interval);
                return false;
            }

            // An existing event or an unclassified conflict stays bounded.
            // The reservation is kept for the next attempt and returned only when the message gives up.
            message.MarkFailed(
                "Aguardar: mensagem recente para este destinatário ou evento já reservado.",
                clock.GetUtcNow()
            );
            if (message.Status == OutboxMessageStatus.Failed)
                attempt.SetSmsRefundReason("Bloqueado pelo intervalo entre mensagens");
            return false;
        }
        return true;
    }

    private async Task<bool> PrepareProviderRequestAsync(
        DbContext db,
        Claimed item,
        DispatchAttempt attempt,
        DispatchContext context,
        CancellationToken ct
    )
    {
        var message = attempt.Message;
        // Persist the destination for callback matching after erasure, only while this claim still owns the row.
        var ready = await db.Set<OutboxMessage>()
            .Where(x =>
                x.Id == message.Id
                && x.Status == OutboxMessageStatus.Processing
                && x.NextAttemptAt == item.NextAttemptAt
                && !x.Recipient.StartsWith(ErasedRecipient.Prefix)
            )
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Recipient, message.Recipient), ct);
        if (ready == 0)
        {
            message.MarkRejected(
                "Não enviado: mensagem retirada antes do pedido ao fornecedor.",
                clock.GetUtcNow()
            );
            // Deferred to CompleteDispatchAsync so a worker that lost its claim never releases or refunds.
            attempt.ReleaseCooldownOnCommit = true;
            attempt.SetSmsRefundReason("Mensagem retirada antes do pedido");
            return false;
        }
        ct.ThrowIfCancellationRequested();
        var sendAt = clock.GetUtcNow();
        if (
            (context.RetryDeadline ?? message.ExpiresAt) is { } cutoff
            && (
                sendAt >= cutoff
                || (
                    context.RetryDeadline is not null
                    && message.AttemptCount > 0
                    && WithinSendingWindow(sendAt, context.TimeZone) != sendAt
                )
            )
        )
        {
            attempt.ReleaseCooldownOnCommit = true;
            Postpone(attempt, context, sendAt);
            return false;
        }
        return true;
    }

    private static async Task<GatewayResult> SendToProviderAsync(
        IServiceProvider services,
        OutboxMessage message,
        DispatchContext context,
        bool sms
    )
    {
        // Let the provider timeout govern the request so shutdown can still persist its result.
        return sms
            ? await services
                .GetRequiredService<ISmsGateway>()
                .SendAsync(
                    new SmsSubmission(message.Id, message.Recipient, message.Content, context.SmsSender!),
                    CancellationToken.None
                )
            : await services
                .GetRequiredService<IEmailGateway>()
                .SendAsync(
                    new EmailSubmission(
                        message.Id,
                        message.Recipient,
                        message.RecipientName,
                        message.Subject ?? context.ClinicName,
                        message.Content,
                        context.ClinicName,
                        message.OrganizationId
                    ),
                    CancellationToken.None
                );
    }
}
