using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace GabineteFlow.Communications;

/// <summary>Reserves permission to attempt once; never sends or retries anything.
/// One autocommit statement on its own connection: it survives a rollback or crash of the caller, and database
/// time plus exclusion constraints arbitrate concurrent processes (no read-then-write race, no memory lock).</summary>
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

        await using var command = dataSource.CreateCommand(
            $"""
            WITH instant AS MATERIALIZED (SELECT clock_timestamp() AS now)
            INSERT INTO {CommunicationsSchema.Name}.communication_reservations
                ("Id", "OrganizationId", "Channel", "RecipientKey", "ClientKey", "EventKey", "ReservedAt", "BlockedUntil")
            SELECT $1, $2, $3, $4, $5, $6, now, now + $7 * interval '1 second' FROM instant
            ON CONFLICT DO NOTHING
            """
        );
        command.Parameters.Add(new() { Value = Guid.NewGuid() });
        command.Parameters.Add(new() { Value = organizationId });
        command.Parameters.Add(new() { Value = channel });
        command.Parameters.Add(new() { Value = Hash(channel, contact) });
        command.Parameters.Add(
            new() { Value = clientId is null ? DBNull.Value : Hash("client", clientId.Trim()) }
        );
        command.Parameters.Add(new() { Value = Hash("event", businessEventId.Trim()) });
        command.Parameters.Add(new() { Value = MinimumIntervalSeconds });
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task ReleaseAsync(Guid organizationId, string channel, string eventKey, CancellationToken ct)
    {
        var secret = configuration["Communications:RecipientHashKey"];
        if (
            organizationId == Guid.Empty
            || string.IsNullOrWhiteSpace(eventKey)
            || secret is null
            || secret.Length < 32
        )
            throw new ArgumentException("Empresa, evento de negócio ou chave de reserva inválidos.");
        var hash = Convert.ToHexString(
            HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(secret),
                Encoding.UTF8.GetBytes($"{organizationId:N}:event:{eventKey.Trim()}")
            )
        );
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
