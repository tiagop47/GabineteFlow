using System.Security.Cryptography;
using System.Text;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace GabineteFlow.Communications;

internal static class ErasedRecipient
{
    public const string Prefix = "erased:";
    public const string DisplayName = "Paciente anonimizado";

    public static string? Fingerprint(Guid messageId, string recipient, IConfiguration configuration)
    {
        var secret = configuration["Communications:RecipientHashKey"];
        if (secret is null || secret.Length < 32)
            return null;
        return Prefix
            + Convert.ToHexString(
                HMACSHA256.HashData(
                    Encoding.UTF8.GetBytes(secret),
                    Encoding.UTF8.GetBytes($"erasure:{messageId:N}:{recipient.Trim().ToLowerInvariant()}")
                )
            );
    }
}

internal sealed class CommunicationPrivacyService(
    ICommunicationsDatabase database,
    IConfiguration configuration
) : ICommunicationPrivacyService
{
    internal static async Task ProtectNewMessagesAsync(
        DbContext db,
        IConfiguration configuration,
        CancellationToken ct
    )
    {
        var pending = db
            .ChangeTracker.Entries<OutboxMessage>()
            .Where(x => x.State == EntityState.Added)
            .Select(x => x.Entity)
            .ToList();
        if (pending.Count > 0 && db.Database.CurrentTransaction is null)
            throw new InvalidOperationException(
                "Message insertion requires the saving context's transaction."
            );
        var patients = new Dictionary<(Guid Organization, Guid Patient), List<OutboxMessage>>();
        foreach (var message in pending)
        {
            var patientId = message.BirthdayPatientId;
            if (patientId is null && message.AppointmentId is { } appointmentId)
                patientId =
                    db.ChangeTracker.Entries<Appointment>()
                        .Where(x =>
                            x.Entity.Id == appointmentId && x.Entity.OrganizationId == message.OrganizationId
                        )
                        .Select(x => (Guid?)x.Entity.PatientId)
                        .SingleOrDefault()
                    ?? await db.Set<Appointment>()
                        .AsNoTracking()
                        .Where(x => x.Id == appointmentId && x.OrganizationId == message.OrganizationId)
                        .Select(x => (Guid?)x.PatientId)
                        .SingleOrDefaultAsync(ct);
            if (patientId is not { } id)
                continue;
            var key = (message.OrganizationId, id);
            if (!patients.TryGetValue(key, out var messages))
                patients[key] = messages = [];
            messages.Add(message);
        }

        foreach (var (key, messages) in patients.OrderBy(x => x.Key.Organization).ThenBy(x => x.Key.Patient))
        {
            await db.LockPatientMessagesAsync(key.Organization, key.Patient, ct);
            var erased =
                db.ChangeTracker.Entries<Patient>()
                    .Any(x =>
                        x.Entity.OrganizationId == key.Organization
                        && x.Entity.Id == key.Patient
                        && x.Entity.IsAnonymized
                    )
                || await db.Set<Patient>()
                    .AsNoTracking()
                    .AnyAsync(
                        x => x.OrganizationId == key.Organization && x.Id == key.Patient && x.IsAnonymized,
                        ct
                    );
            if (!erased)
                continue;
            foreach (var message in messages)
            {
                message.ErasePersonalData(
                    Redact(message.Id, message.Channel, message.Recipient, configuration)
                );
                message.Cancel("Paciente anonimizado antes do planeamento.");
            }
        }
    }

    private static string Redact(
        Guid messageId,
        string channel,
        string recipient,
        IConfiguration configuration
    ) =>
        recipient.StartsWith(ErasedRecipient.Prefix, StringComparison.Ordinal) ? recipient
        : channel == "email"
            ? ErasedRecipient.Fingerprint(messageId, recipient, configuration)
                ?? throw new DomainException(
                    "Configure a chave de proteção dos contactos antes de anonimizar mensagens de email."
                )
        : ErasedRecipient.Prefix;

    public async Task ErasePatientMessagesAsync(Guid organizationId, Guid patientId, CancellationToken ct)
    {
        var db = database.Context;
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Message erasure requires the patient's transaction.");
        await db.LockPatientMessagesAsync(organizationId, patientId, ct);

        var appointments = db.Set<Appointment>()
            .Where(x => x.OrganizationId == organizationId && x.PatientId == patientId)
            .Select(x => x.Id);
        var ids = await db.Set<OutboxMessage>()
            .AsNoTracking()
            .Where(x =>
                x.OrganizationId == organizationId
                && (
                    x.BirthdayPatientId == patientId
                    || (x.AppointmentId.HasValue && appointments.Contains(x.AppointmentId.Value))
                )
            )
            .OrderBy(x => x.Id)
            .Select(x => x.Id)
            .ToArrayAsync(ct);
        if (ids.Length == 0)
            return;

        // Row locking is a PostgreSQL primitive: one ordered FOR UPDATE locks and reads every candidate so a
        // worker redirecting before HTTP serializes against the erasure. Ordered by Id like the candidate scan.
        var lockedRows = await db
            .Database.SqlQuery<LockedMessageRow>(
                $"""
                SELECT "Id", "Channel", "Recipient"
                FROM communications.outbox_messages
                WHERE "OrganizationId" = {organizationId} AND "Id" = ANY({ids})
                ORDER BY "Id"
                FOR UPDATE
                """
            )
            .ToListAsync(ct);
        if (lockedRows.Count == 0)
            return;

        var lockedIds = lockedRows.Select(x => x.Id).ToArray();
        var redactedRecipients = lockedRows
            .Select(x => Redact(x.Id, x.Channel, x.Recipient, configuration))
            .ToArray();

        // Keep states, provider IDs and reservations: an ambiguous send must remain reconcilable.
        await db.Database.ExecuteSqlRawAsync(
            """
            UPDATE communications.outbox_messages AS m
            SET
                "Status" = CASE
                    WHEN m."Status" = @pendingStatus
                     AND m."AttemptCount" = 0
                     AND NOT EXISTS (
                         SELECT 1
                         FROM communications.sms_ledger AS l
                         WHERE l."OrganizationId" = @org
                           AND l."MessageId" = m."Id"
                           AND l."Kind" = @reserveKind
                     )
                    THEN @cancelledStatus
                    ELSE m."Status"
                END,
                "Recipient" = v.recipient,
                "RecipientName" = NULL,
                "Subject" = NULL,
                "Content" = '',
                "LastError" = NULL
            FROM unnest(@ids, @recipients) AS v(id, recipient)
            WHERE m."OrganizationId" = @org
              AND m."Id" = v.id
            """,
            [
                new NpgsqlParameter("org", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = organizationId },
                new NpgsqlParameter("pendingStatus", NpgsqlTypes.NpgsqlDbType.Integer)
                {
                    Value = (int)OutboxMessageStatus.Pending,
                },
                new NpgsqlParameter("cancelledStatus", NpgsqlTypes.NpgsqlDbType.Integer)
                {
                    Value = (int)OutboxMessageStatus.Cancelled,
                },
                new NpgsqlParameter("reserveKind", NpgsqlTypes.NpgsqlDbType.Text)
                {
                    Value = nameof(SmsLedgerKind.Reserve),
                },
                new NpgsqlParameter("ids", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Uuid)
                {
                    Value = lockedIds,
                },
                new NpgsqlParameter(
                    "recipients",
                    NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text
                )
                {
                    Value = redactedRecipients,
                },
            ],
            ct
        );
    }

    internal sealed record LockedMessageRow(Guid Id, string Channel, string Recipient);
}
