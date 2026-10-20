using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace GabineteFlow.Communications;

public interface IMailgunDeliveryReports
{
    /// <summary>HTTP status only. Never returns provider data, contacts or secrets.</summary>
    Task<int> ReceiveAsync(JsonElement payload, CancellationToken ct);
}

internal sealed class WebhookReceipt
{
    public string TokenHash { get; private set; } = "";
    public string PayloadHash { get; private set; } = "";
    public DateTimeOffset ReceivedAt { get; private set; }
}

/// <summary>Mailgun's documented event envelope; transport is HTTPS and HMAC authenticates timestamp + token.
/// Store the token and payload hash atomically with the state change, across all API instances.</summary>
internal sealed class MailgunDeliveryReports(
    NpgsqlDataSource source,
    IConfiguration configuration,
    TimeProvider clock
) : IMailgunDeliveryReports
{
    internal static string? String(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    internal static bool Authentic(JsonElement payload, string key, DateTimeOffset now)
    {
        if (
            payload.ValueKind != JsonValueKind.Object
            || !payload.TryGetProperty("signature", out var signature)
        )
            return false;
        var timestamp = String(signature, "timestamp");
        var token = String(signature, "token");
        var digest = String(signature, "signature");
        if (
            token is not { Length: 50 }
            || digest is not { Length: 64 }
            || !long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            // Accommodates provider retries; terminal state changes and replay protection are persistent.
            || seconds < now.ToUnixTimeSeconds() - 86400
            || seconds > now.ToUnixTimeSeconds() + 300
        )
            return false;
        try
        {
            var expected = HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(key),
                Encoding.UTF8.GetBytes(timestamp + token)
            );
            return CryptographicOperations.FixedTimeEquals(expected, Convert.FromHexString(digest));
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public async Task<int> ReceiveAsync(JsonElement payload, CancellationToken ct)
    {
        var key = configuration["Mailgun:WebhookSigningKey"];
        if (string.IsNullOrWhiteSpace(key))
            return 503;
        if (payload.ValueKind != JsonValueKind.Object || !Authentic(payload, key, clock.GetUtcNow()))
            return 401;
        if (!payload.TryGetProperty("event-data", out var data) || data.ValueKind != JsonValueKind.Object)
            return 400;
        var type = String(data, "event");
        var terminalFailure = type == "failed" && String(data, "severity") == "permanent";
        if (type != "delivered" && !terminalFailure)
            return 200; // Temporary failures remain the provider's responsibility, without a second send.
        if (
            data.TryGetProperty("flags", out var flags)
            && flags.ValueKind == JsonValueKind.Object
            && flags.TryGetProperty("is-test-mode", out var test)
            && test.ValueKind == JsonValueKind.True
        )
            return 200; // A simulated Mailgun delivery is never a real delivery.
        if (
            !data.TryGetProperty("user-variables", out var variables)
            || !Guid.TryParse(String(variables, "gf-message"), out var messageId)
        )
            return 200; // Other applications may share this Mailgun account.
        var recipient = String(data, "recipient");
        if (
            string.IsNullOrWhiteSpace(recipient)
            || !data.TryGetProperty("domain", out var domain)
            || !string.Equals(
                String(domain, "name"),
                configuration["Mailgun:Domain"],
                StringComparison.OrdinalIgnoreCase
            )
            || !data.TryGetProperty("timestamp", out var time)
            || time.ValueKind != JsonValueKind.Number
            || !time.TryGetDouble(out var seconds)
            || !double.IsFinite(seconds)
            || seconds < 0
            || seconds > clock.GetUtcNow().ToUnixTimeSeconds() + 300
        )
            return 400;
        var at = DateTimeOffset.UnixEpoch.AddSeconds(seconds);
        var token = String(payload.GetProperty("signature"), "token")!;
        var tokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        var payloadHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload.GetRawText())));
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        // Authenticated provider callback only: locate exactly one outbox row independently of browser tenancy.
        await using (
            var bypass = new NpgsqlCommand(
                "SELECT set_config('app.tenant_bypass', 'on', true)",
                connection,
                transaction
            )
        )
            await bypass.ExecuteNonQueryAsync(ct);
        await using (
            var receipt = new NpgsqlCommand(
                """
                INSERT INTO communications.webhook_receipts ("TokenHash", "PayloadHash", "ReceivedAt")
                VALUES ($1, $2, $3) ON CONFLICT DO NOTHING
                """,
                connection,
                transaction
            )
        )
        {
            receipt.Parameters.AddWithValue(tokenHash);
            receipt.Parameters.AddWithValue(payloadHash);
            receipt.Parameters.AddWithValue(clock.GetUtcNow());
            if (await receipt.ExecuteNonQueryAsync(ct) == 0)
            {
                await using var existing = new NpgsqlCommand(
                    "SELECT \"PayloadHash\" FROM communications.webhook_receipts WHERE \"TokenHash\" = $1",
                    connection,
                    transaction
                );
                existing.Parameters.AddWithValue(tokenHash);
                return (string?)await existing.ExecuteScalarAsync(ct) == payloadHash ? 200 : 401;
            }
        }
        int? status;
        await using (
            var find = new NpgsqlCommand(
                """
                SELECT "Status" FROM communications.outbox_messages
                WHERE "Id" = $1 AND "Channel" = 'email' AND lower("Recipient") = lower($2)
                AND "CreatedAt" <= $3 FOR UPDATE
                """,
                connection,
                transaction
            )
        )
        {
            find.Parameters.AddWithValue(messageId);
            find.Parameters.AddWithValue(recipient);
            find.Parameters.AddWithValue(at);
            status = (int?)await find.ExecuteScalarAsync(ct);
        }
        if (
            status
            is (int)OutboxMessageStatus.Accepted
                or (int)OutboxMessageStatus.Unknown
                or (int)OutboxMessageStatus.Processing
        )
        {
            await using var update = new NpgsqlCommand(
                """
                UPDATE communications.outbox_messages SET "Status" = $2,
                "DeliveredAt" = $3, "LastError" = $4, "AcceptedAt" = COALESCE("AcceptedAt", $5)
                WHERE "Id" = $1
                """,
                connection,
                transaction
            );
            update.Parameters.AddWithValue(messageId);
            update.Parameters.AddWithValue(
                (int)(terminalFailure ? OutboxMessageStatus.Failed : OutboxMessageStatus.Delivered)
            );
            update.Parameters.AddWithValue(
                NpgsqlTypes.NpgsqlDbType.TimestampTz,
                terminalFailure ? DBNull.Value : at
            );
            update.Parameters.AddWithValue(
                NpgsqlTypes.NpgsqlDbType.Text,
                terminalFailure ? "mailgun_delivery_failed" : DBNull.Value
            );
            update.Parameters.AddWithValue(at);
            await update.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return 200;
    }
}
