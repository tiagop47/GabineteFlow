using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Communications;

internal sealed class OutboxSendFence(
    TimeProvider clock,
    Action<OutboxProcessor.DispatchAttempt, DispatchContext, DateTimeOffset> postpone
)
{
    private void Postpone(
        OutboxProcessor.DispatchAttempt attempt,
        DispatchContext context,
        DateTimeOffset next
    )
    {
        postpone(attempt, context, next);
    }

    public async Task<bool> PrepareProviderRequestAsync(
        DbContext db,
        OutboxProcessor.Claimed item,
        OutboxProcessor.DispatchAttempt attempt,
        DispatchContext context,
        CancellationToken ct
    )
    {
        var message = attempt.Message;
        if (context.PatientId is { } patientId)
        {
            await LockDispatchRecipientAsync(db, message, patientId, ct);
            if (!await ConfirmDispatchRecipientAsync(db, attempt, context, patientId, ct))
            {
                return false;
            }
        }

        if (await ConfirmChannelConfigurationAsync(db, message, ct) is { } configDenial)
        {
            RejectBeforeProvider(attempt, configDenial);
            return false;
        }

        // Persist the destination for callback matching after erasure, only while this claim still owns the row.
        var ready = await db.Set<OutboxMessage>()
            .Where(x =>
                x.Id == message.Id
                && x.OrganizationId == message.OrganizationId
                && x.Status == OutboxMessageStatus.Processing
                && x.NextAttemptAt == item.NextAttemptAt
                && !x.Recipient.StartsWith(ErasedRecipient.Prefix)
            )
            .ExecuteUpdateAsync(
                set =>
                    set.SetProperty(x => x.Recipient, message.Recipient)
                        .SetProperty(x => x.SubmissionStarted, true)
                        .SetProperty(x => x.AnySubmissionStarted, true),
                ct
            );
        if (ready == 0)
        {
            message.MarkRejected(
                "Não enviado: mensagem retirada antes do pedido ao fornecedor.",
                clock.GetUtcNow()
            );
            attempt.ReleaseCooldownOnCommit = true;
            attempt.SetSmsRefundReason("Mensagem retirada antes do pedido");
            return false;
        }

        var sendAt = clock.GetUtcNow();
        if (ProviderWindowClosed(message, context, sendAt))
        {
            attempt.ReleaseCooldownOnCommit = true;
            Postpone(attempt, context, sendAt);
            return false;
        }

        return true;
    }

    private static async Task<string?> ConfirmChannelConfigurationAsync(
        DbContext db,
        OutboxMessage message,
        CancellationToken ct
    )
    {
        // Serialize the last settings and template checks with concurrent edits up to the point of submission.
        var rows = await db.Set<CommunicationSettings>()
            .FromSqlInterpolated(
                $"""
                SELECT * FROM communications."CommunicationSettings"
                WHERE "ClinicId" = {message.ClinicId} FOR SHARE
                """
            )
            .AsNoTracking()
            .ToListAsync(ct);
        var settings = rows.SingleOrDefault();
        if (settings is null)
        {
            return "comunicações não configuradas";
        }

        var channel = message.Channel == "sms" ? CommunicationChannel.Sms : CommunicationChannel.Email;
        if (!settings.ChannelEnabled(channel))
        {
            return "canal desativado";
        }

        if (message.MessageType == BirthdaySchedule.MessageType && !settings.BirthdaySmsEnabled)
        {
            return "aniversário desligado, inválido ou expirado";
        }

        if (
            OutboxDispatchResolver.UsesAutomationTemplate(message)
            && !OutboxDispatchResolver.HasAutomationEnabled(message, settings)
        )
        {
            return OutboxDispatchResolver.AutomationDisabledReason;
        }

        if (message.TemplateId is { } templateId)
        {
            var templates = await db.Set<MessageTemplate>()
                .FromSqlInterpolated(
                    $"""
                    SELECT * FROM communications."MessageTemplates"
                    WHERE "ClinicId" = {message.ClinicId} AND "Id" = {templateId} FOR SHARE
                    """
                )
                .AsNoTracking()
                .ToListAsync(ct);
            if (
                templates.SingleOrDefault() is not { Active: true } template
                || template.Channel != message.Channel
            )
            {
                return "modelo removido ou desativado";
            }
        }

        return null;
    }

    private static async Task LockDispatchRecipientAsync(
        DbContext db,
        OutboxMessage message,
        Guid patientId,
        CancellationToken ct
    )
    {
        if (message.AppointmentId is { } appointmentId)
        {
            await db.LockAppointmentNotificationsAsync(appointmentId, ct);
        }

        await db.LockPatientMessagesAsync(message.OrganizationId, patientId, ct);

        // Row locks also cover edits that do not plan notifications (e.g. appointment completion or contact edits).
        if (message.AppointmentId is { } id)
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                SELECT 1 FROM "Appointments" WHERE "Id" = {id} AND "ClinicId" = {message.ClinicId}
                AND "OrganizationId" = {message.OrganizationId} FOR SHARE
                """,
                ct
            );
        }

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT 1 FROM "Patients" WHERE "Id" = {patientId} AND "OrganizationId" = {message.OrganizationId}
            FOR SHARE
            """,
            ct
        );
    }

    private async Task<bool> ConfirmDispatchRecipientAsync(
        DbContext db,
        OutboxProcessor.DispatchAttempt attempt,
        DispatchContext context,
        Guid patientId,
        CancellationToken ct
    )
    {
        var message = attempt.Message;
        var now = clock.GetUtcNow();
        var recipient = message.AppointmentId is { } id
            ? await OutboxDispatchResolver.ResolveAppointmentRecipientAsync(db, message, id, now, ct)
            : await ReloadBirthdayContactAsync(db, message, patientId, context.Birthday, ct);
        var channel = message.Channel == "sms" ? CommunicationChannel.Sms : CommunicationChannel.Email;
        var purpose =
            message.Purpose == "promotional"
                ? CommunicationPurpose.Promotional
                : CommunicationPurpose.Transactional;
        var denial =
            recipient.Denied
            ?? CommunicationPolicy.EvaluatePreferences(channel, purpose, recipient.Preferences)?.Code;
        if (denial is not null || recipient.PatientId != patientId)
        {
            RejectBeforeProvider(attempt, denial ?? "paciente alterado antes do pedido ao fornecedor.");
            return false;
        }

        if (recipient.CurrentRecipient is not null)
        {
            // The new contact must pass the allowlist, pricing and cooldown before it can receive the message.
            attempt.ReleaseCooldownOnCommit = true;
            Postpone(attempt, context, now);
            return false;
        }

        return true;
    }

    private static async Task<OutboxDispatchResolver.ResolvedRecipient> ReloadBirthdayContactAsync(
        DbContext db,
        OutboxMessage message,
        Guid patientId,
        BirthdayEvidence? evidence,
        CancellationToken ct
    )
    {
        var patient = await db.Set<Patient>()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.OrganizationId == message.OrganizationId && x.Id == patientId, ct);
        if (patient is not { Active: true, IsAnonymized: false })
        {
            return OutboxDispatchResolver.ResolvedRecipient.Deny("paciente inexistente ou inativo");
        }

        var dateError = await ConfirmBirthdaySourceAsync(db, message, patient, evidence, ct);
        return dateError is null
            ? await OutboxDispatchResolver.ResolveBirthdayContactAsync(db, message, patient, ct)
            : OutboxDispatchResolver.ResolvedRecipient.Deny(dateError);
    }

    // The date or its source can change while credits and cooldown are reserved. Keep XD reads outside locks.
    private static async Task<string?> ConfirmBirthdaySourceAsync(
        DbContext db,
        OutboxMessage message,
        Patient patient,
        BirthdayEvidence? evidence,
        CancellationToken ct
    )
    {
        if (evidence is null)
        {
            return "sem aniversário válido confirmado na origem da ficha";
        }

        var links = db.Set<ExternalCustomerReference>().AsNoTracking();
        if (evidence.XdLinkId is { } linkId)
        {
            var current = await OutboxDispatchResolver
                .OrderAuthoritativeLinks(links, message.ClinicId, patient.Id, message.BirthdayConnectionId)
                .Select(x => x.Id)
                .FirstOrDefaultAsync(ct);
            return current == linkId ? null : "ligação XD alterada ou noutro gabinete";
        }

        if (await links.AnyAsync(x => x.PatientId == patient.Id, ct))
        {
            return "ligação XD alterada ou noutro gabinete";
        }

        return evidence.LocalDate is { } date && patient.BirthDate == date
            ? null
            : "sem aniversário válido confirmado na origem da ficha";
    }

    internal void RejectBeforeProvider(OutboxProcessor.DispatchAttempt attempt, string reason)
    {
        attempt.Message.MarkRejected("Não enviado: " + reason, clock.GetUtcNow());
        // CompleteDispatchAsync only compensates while this worker still owns the claim.
        attempt.ReleaseCooldownOnCommit = true;
        attempt.SetSmsRefundReason("SMS não enviado: " + reason);
    }

    private static bool ProviderWindowClosed(
        OutboxMessage message,
        DispatchContext context,
        DateTimeOffset sendAt
    )
    {
        return (context.RetryDeadline ?? message.ExpiresAt) is { } cutoff
            && (
                sendAt >= cutoff
                || (
                    context.RetryDeadline is not null
                    && message.AttemptCount > 0
                    && OutboxProcessor.WithinSendingWindow(sendAt, context.TimeZone) != sendAt
                )
            );
    }
}
