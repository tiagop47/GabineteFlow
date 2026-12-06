using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Communications;

internal sealed partial class OutboxProcessor
{
    private async Task<bool> PrepareProviderRequestAsync(
        DbContext db,
        Claimed item,
        DispatchAttempt attempt,
        DispatchContext context,
        CancellationToken ct
    )
    {
        var message = attempt.Message;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (context.PatientId is { } patientId)
        {
            await LockDispatchRecipientAsync(db, message, patientId, ct);
            if (!await ConfirmDispatchRecipientAsync(db, attempt, context, patientId, ct))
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
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Recipient, message.Recipient), ct);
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

        // Commit is the point at which the request is in flight. Never hold database locks during HTTP.
        await transaction.CommitAsync(ct);
        return true;
    }

    private static async Task LockDispatchRecipientAsync(
        DbContext db,
        OutboxMessage message,
        Guid patientId,
        CancellationToken ct
    )
    {
        if (message.AppointmentId is { } appointmentId)
            await db.LockAppointmentNotificationsAsync(appointmentId, ct);
        await db.LockPatientMessagesAsync(message.OrganizationId, patientId, ct);

        // Row locks also cover edits that do not plan notifications (e.g. appointment completion or contact edits).
        if (message.AppointmentId is { } id)
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                SELECT 1 FROM "Appointments" WHERE "Id" = {id} AND "ClinicId" = {message.ClinicId}
                AND "OrganizationId" = {message.OrganizationId} FOR SHARE
                """,
                ct
            );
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
        DispatchAttempt attempt,
        DispatchContext context,
        Guid patientId,
        CancellationToken ct
    )
    {
        var message = attempt.Message;
        var now = clock.GetUtcNow();
        var recipient = message.AppointmentId is { } id
            ? await ResolveAppointmentRecipientAsync(db, message, id, now, ct)
            : await ReloadBirthdayContactAsync(db, message, patientId, ct);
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

    private static async Task<ResolvedRecipient> ReloadBirthdayContactAsync(
        DbContext db,
        OutboxMessage message,
        Guid patientId,
        CancellationToken ct
    )
    {
        var patient = await db.Set<Patient>()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.OrganizationId == message.OrganizationId && x.Id == patientId, ct);
        return patient is { Active: true, IsAnonymized: false }
            ? await ResolveBirthdayContactAsync(db, message, patient, ct)
            : ResolvedRecipient.Deny("paciente inexistente ou inativo");
    }

    private void RejectBeforeProvider(DispatchAttempt attempt, string reason)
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
    ) =>
        (context.RetryDeadline ?? message.ExpiresAt) is { } cutoff
        && (
            sendAt >= cutoff
            || (
                context.RetryDeadline is not null
                && message.AttemptCount > 0
                && WithinSendingWindow(sendAt, context.TimeZone) != sendAt
            )
        );
}
