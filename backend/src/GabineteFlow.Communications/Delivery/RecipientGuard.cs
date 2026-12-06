using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace GabineteFlow.Communications;

/// <summary>Reserves permission to attempt once; never sends or retries anything.
/// Its own transaction survives caller rollback. Database time and exclusion constraints arbitrate intervals.</summary>
internal sealed class RecipientGuard(NpgsqlDataSource dataSource, IConfiguration configuration)
    : IRecipientCooldown
{
    public const int MinimumIntervalSeconds = 60;

    // Inputs must come from authorized server-side business records, never trusted request identity fields.
    public async Task<bool> TryReserveAsync(
        Guid organizationId,
        string channel,
        string recipient,
        string businessEventId,
        string? clientId,
        CancellationToken ct
    ) => (await ReserveAsync(organizationId, channel, recipient, businessEventId, clientId, ct)).Acquired;

    public async Task<RecipientReservation> ReserveAsync(
        Guid organizationId,
        string channel,
        string recipient,
        string businessEventId,
        string? clientId,
        CancellationToken ct
    )
    {
        if (
            organizationId == Guid.Empty
            || string.IsNullOrWhiteSpace(businessEventId)
            || businessEventId.Length > 200
            || clientId is not null && (string.IsNullOrWhiteSpace(clientId) || clientId.Length > 200)
        )
            throw new ArgumentException("Empresa, cliente ou evento de negócio inválido.");
        var secret = configuration["Communications:RecipientHashKey"];
        if (secret is null || secret.Length < 32)
            throw new InvalidOperationException(
                "Configure Communications:RecipientHashKey com um segredo estável de pelo menos 32 caracteres."
            );
        channel = channel.Trim().ToLowerInvariant();
        var contact = NormalizeRecipient(channel, recipient);

        string Hash(string scope, string value) =>
            Convert.ToHexString(
                HMACSHA256.HashData(
                    Encoding.UTF8.GetBytes(secret),
                    Encoding.UTF8.GetBytes($"{organizationId:N}:{scope}:{value}")
                )
            );

        var recipientKey = Hash(channel, contact);
        var clientKey = clientId is null ? null : Hash("client", clientId.Trim());
        var eventKey = Hash("event", businessEventId.Trim());

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(
            System.Data.IsolationLevel.ReadCommitted,
            ct
        );
        // The indexes also include recipient or client. Serialize the event even when both identities change.
        await using (
            var lockEvent = new NpgsqlCommand(
                "SELECT pg_advisory_xact_lock(hashtextextended($1, 0))",
                connection,
                transaction
            )
        )
        {
            lockEvent.Parameters.Add(new() { Value = $"communications:event:{channel}:{eventKey}" });
            await lockEvent.ExecuteNonQueryAsync(ct);
        }

        await using var command = new NpgsqlCommand(
            $"""
            WITH instant AS MATERIALIZED (SELECT clock_timestamp() AS now),
            existing_event AS MATERIALIZED (
                SELECT 1 FROM {CommunicationsSchema.Name}.communication_reservations
                WHERE "OrganizationId" = $2 AND "Channel" = $3 AND "EventKey" = $6
            ),
            inserted AS (
                INSERT INTO {CommunicationsSchema.Name}.communication_reservations
                    ("Id", "OrganizationId", "Channel", "RecipientKey", "ClientKey", "EventKey", "ReservedAt", "BlockedUntil")
                SELECT $1, $2, $3, $4, $5, $6, now, now + $7 * interval '1 second' FROM instant
                WHERE NOT EXISTS (SELECT 1 FROM existing_event)
                ON CONFLICT DO NOTHING RETURNING 1
            )
            SELECT EXISTS (SELECT 1 FROM inserted), EXISTS (SELECT 1 FROM existing_event), now FROM instant
            """,
            connection,
            transaction
        );
        command.Parameters.Add(new() { Value = Guid.NewGuid() });
        command.Parameters.Add(new() { Value = organizationId });
        command.Parameters.Add(new() { Value = channel });
        command.Parameters.Add(new() { Value = recipientKey });
        command.Parameters.Add(
            new() { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text, Value = (object?)clientKey ?? DBNull.Value }
        );
        command.Parameters.Add(new() { Value = eventKey });
        command.Parameters.Add(new() { Value = MinimumIntervalSeconds });
        bool acquired;
        bool eventReserved;
        DateTime attemptedAt;
        await using (var result = await command.ExecuteReaderAsync(ct))
        {
            await result.ReadAsync(ct);
            acquired = result.GetBoolean(0);
            eventReserved = result.GetBoolean(1);
            attemptedAt = result.GetDateTime(2);
        }

        TimeSpan? remaining = null;
        if (!acquired && !eventReserved)
        {
            // A fresh snapshot can see the row a concurrent INSERT committed while our INSERT waited.
            // Only overlapping rows explain the conflict. If the evidence disappeared, stay bounded.
            await using var blockers = new NpgsqlCommand(
                $"""
                SELECT CASE WHEN bool_or("EventKey" = $3) THEN NULL
                       ELSE max("BlockedUntil") - clock_timestamp() END
                FROM {CommunicationsSchema.Name}.communication_reservations
                WHERE "OrganizationId" = $1 AND "Channel" = $2
                  AND ("EventKey" = $3 OR (
                    ("RecipientKey" = $4 OR "ClientKey" = $5)
                    AND "BlockedUntil" > $6 AND "ReservedAt" < $6 + $7 * interval '1 second'
                  ))
                """,
                connection,
                transaction
            );
            blockers.Parameters.Add(new() { Value = organizationId });
            blockers.Parameters.Add(new() { Value = channel });
            blockers.Parameters.Add(new() { Value = eventKey });
            blockers.Parameters.Add(new() { Value = recipientKey });
            blockers.Parameters.Add(
                new()
                {
                    NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text,
                    Value = (object?)clientKey ?? DBNull.Value,
                }
            );
            blockers.Parameters.Add(new() { Value = attemptedAt });
            blockers.Parameters.Add(new() { Value = MinimumIntervalSeconds });
            if (await blockers.ExecuteScalarAsync(ct) is TimeSpan interval)
                remaining = interval > TimeSpan.Zero ? interval : TimeSpan.FromSeconds(1);
        }
        await transaction.CommitAsync(ct);
        return new(acquired, remaining);
    }

    private const string ReleaseReservationSql = $"""
        DELETE FROM {CommunicationsSchema.Name}.communication_reservations
        WHERE "OrganizationId" = @organizationId AND "Channel" = @channel AND "EventKey" = @eventKey
        """;

    private static string EventHash(IConfiguration configuration, Guid organizationId, string eventKey)
    {
        var secret = configuration["Communications:RecipientHashKey"];
        if (
            organizationId == Guid.Empty
            || string.IsNullOrWhiteSpace(eventKey)
            || secret is null
            || secret.Length < 32
        )
            throw new ArgumentException("Empresa, evento de negócio ou chave de reserva inválidos.");
        return Convert.ToHexString(
            HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(secret),
                Encoding.UTF8.GetBytes($"{organizationId:N}:event:{eventKey.Trim()}")
            )
        );
    }

    public async Task ReleaseAsync(Guid organizationId, string channel, string eventKey, CancellationToken ct)
    {
        var hash = EventHash(configuration, organizationId, eventKey);
        await using var command = dataSource.CreateCommand(
            $"""
            DELETE FROM {CommunicationsSchema.Name}.communication_reservations
            WHERE "OrganizationId" = $1 AND "Channel" = $2 AND "EventKey" = $3
            """
        );
        command.Parameters.Add(new() { Value = organizationId });
        command.Parameters.Add(new() { Value = channel.Trim().ToLowerInvariant() });
        command.Parameters.Add(new() { Value = hash });
        await command.ExecuteNonQueryAsync(ct);
    }

    // Dispatch calls this inside the transaction that relinquishes Processing so a crash or concurrent claim
    // can never observe Pending while the EventKey reservation is still present.
    internal static Task<int> ReleaseReservationAsync(
        DbContext db,
        IConfiguration configuration,
        OutboxMessage message,
        CancellationToken ct
    )
    {
        var hash = EventHash(configuration, message.OrganizationId, message.EventKey);
        return db.Database.ExecuteSqlRawAsync(
            ReleaseReservationSql,
            [
                new NpgsqlParameter("organizationId", message.OrganizationId),
                new NpgsqlParameter("channel", message.Channel.Trim().ToLowerInvariant()),
                new NpgsqlParameter("eventKey", hash),
            ],
            ct
        );
    }

    public static string NormalizeRecipient(string channel, string recipient)
    {
        var value = recipient?.Trim() ?? "";
        if (channel == "sms")
        {
            value = string.Concat(value.Where(c => !char.IsWhiteSpace(c) && c is not ('-' or '(' or ')')));
            if (value.StartsWith("00", StringComparison.Ordinal))
                value = "+" + value[2..];
            if (
                value.Length is < 9 or > 16
                || value[0] != '+'
                || value[1] is < '1' or > '9'
                || value[1..].Any(c => c is < '0' or > '9')
            )
                throw new ArgumentException("Indique um número SMS internacional explícito.");
            return value;
        }

        if (
            channel == "email"
            && value.Length <= 254
            && MailAddress.TryCreate(value, out var address)
            && address.Address == value
            && !value.Any(char.IsWhiteSpace)
        )
            return value.ToLowerInvariant();
        throw new ArgumentException("Canal ou destinatário inválido.");
    }
}
