using System.Security.Cryptography;
using System.Text;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace GabineteFlow.Communications;

internal static class ErasedRecipient
{
    public const string Prefix = "erased:";
    public const string DisplayName = "Paciente anonimizado";

    public static string? Fingerprint(Guid messageId, string recipient, IConfiguration configuration)
    {
        var secret = configuration["Communications:RecipientHashKey"];
        if (secret is null || secret.Length < 32)
        {
            return null;
        }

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
        {
            throw new InvalidOperationException(
                "Message insertion requires the saving context's transaction."
            );
        }

        var patients = new Dictionary<(Guid Organization, Guid Patient), List<OutboxMessage>>();
        foreach (var message in pending)
        {
            var patientId = message.BirthdayPatientId;
            if (patientId is null && message.AppointmentId is { } appointmentId)
            {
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
            }

            if (patientId is not { } id)
            {
                continue;
            }

            var key = (message.OrganizationId, id);
            if (!patients.TryGetValue(key, out var messages))
            {
                patients[key] = messages = [];
            }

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
            {
                continue;
            }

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
    )
    {
        return recipient.StartsWith(ErasedRecipient.Prefix, StringComparison.Ordinal) ? recipient
            : channel == "email"
                ? ErasedRecipient.Fingerprint(messageId, recipient, configuration)
                    ?? throw new DomainException(
                        "Configure a chave de proteção dos contactos antes de anonimizar mensagens de email."
                    )
            : ErasedRecipient.Prefix;
    }

    public async Task ErasePatientMessagesAsync(Guid organizationId, Guid patientId, CancellationToken ct)
    {
        var db = database.Context;
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Message erasure requires the patient's transaction.");
        }

        await db.LockPatientMessagesAsync(organizationId, patientId, ct);

        var appointments = db.Set<Appointment>()
            .Where(x => x.OrganizationId == organizationId && x.PatientId == patientId)
            .Select(x => x.Id);
        var messages = await db.Set<OutboxMessage>()
            .AsNoTracking()
            .Where(x =>
                x.OrganizationId == organizationId
                && (
                    x.BirthdayPatientId == patientId
                    || (x.AppointmentId.HasValue && appointments.Contains(x.AppointmentId.Value))
                )
            )
            .OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.Channel })
            .ToListAsync(ct);

        foreach (var message in messages)
        {
            // Row locking is a PostgreSQL primitive: serialize against a worker redirecting before HTTP.
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT \"Id\" FROM communications.outbox_messages WHERE \"OrganizationId\" = {organizationId} AND \"Id\" = {message.Id} FOR UPDATE",
                ct
            );
            var current = await db.Set<OutboxMessage>()
                .AsNoTracking()
                .Where(x => x.OrganizationId == organizationId && x.Id == message.Id)
                .Select(x => x.Recipient)
                .SingleOrDefaultAsync(ct);
            if (current is null)
            {
                continue;
            }

            var recipient = Redact(message.Id, message.Channel, current, configuration);
            // Keep states, provider IDs and reservations: an ambiguous send must remain reconcilable.
            await db.Set<OutboxMessage>()
                .Where(x => x.OrganizationId == organizationId && x.Id == message.Id)
                .ExecuteUpdateAsync(
                    set =>
                        set.SetProperty(
                                x => x.Status,
                                x =>
                                    x.Status == OutboxMessageStatus.Pending
                                    && x.AttemptCount == 0
                                    && !db.Set<SmsLedgerEntry>()
                                        .Any(entry =>
                                            entry.OrganizationId == organizationId
                                            && entry.MessageId == x.Id
                                            && entry.Kind == SmsLedgerKind.Reserve
                                        )
                                        ? OutboxMessageStatus.Cancelled
                                        : x.Status
                            )
                            .SetProperty(x => x.Recipient, recipient)
                            .SetProperty(x => x.RecipientName, (string?)null)
                            .SetProperty(x => x.Subject, (string?)null)
                            .SetProperty(x => x.Content, "")
                            .SetProperty(x => x.LastError, (string?)null),
                    ct
                );
        }
    }
}
