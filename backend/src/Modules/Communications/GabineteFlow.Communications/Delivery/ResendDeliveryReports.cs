using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace GabineteFlow.Communications;

public interface IResendDeliveryReports
{
    /// <summary>HTTP status only. Never returns provider data, contacts or secrets.
    /// <paramref name="rawBody"/> is the exact request body: the Svix signature and the replay hash
    /// cover these bytes, so it must be read without any text decoding first.</summary>
    Task<int> ReceiveAsync(
        string? svixId,
        string? svixTimestamp,
        string? svixSignature,
        byte[] rawBody,
        CancellationToken ct
    );
}

internal sealed class WebhookReceipt
{
    public string TokenHash { get; private set; } = "";
    public string PayloadHash { get; private set; } = "";
    public DateTimeOffset ReceivedAt { get; private set; }
}

/// <summary>Resend's Svix-signed webhook envelope; the signature covers the exact raw body.
/// Store the event id and payload hash atomically with the state change, across all API instances.</summary>
internal sealed class ResendDeliveryReports(
    NpgsqlDataSource source,
    IConfiguration configuration,
    TimeProvider clock,
    IResendWebhookSecrets? webhookSecrets = null
) : IResendDeliveryReports
{
    private const int TimestampToleranceSeconds = 300;
    private const string MessageTag = "gf-message";

    internal static string? String(JsonElement element, string name)
    {
        return
            element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    /// <summary>Decodes a whsec_ signing secret (Base64 after the optional prefix). False when the
    /// secret is absent, empty or not valid Base64 — readiness and webhook verification share this
    /// so a malformed secret can never pass --check-email and fail at runtime.</summary>
    internal static bool TryDecodeSvixSecret(string? secret, [NotNullWhen(true)] out byte[]? key)
    {
        key = null;
        if (string.IsNullOrWhiteSpace(secret))
        {
            return false;
        }

        var raw = secret.Trim();
        if (raw.StartsWith("whsec_", StringComparison.Ordinal))
        {
            raw = raw[6..];
        }

        try
        {
            var decoded = Convert.FromBase64String(raw);
            if (decoded.Length == 0)
            {
                return false;
            }

            key = decoded;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    internal static bool Authentic(
        ReadOnlyMemory<byte> rawBody,
        string svixId,
        string svixTimestamp,
        string svixSignature,
        byte[] key,
        DateTimeOffset now
    )
    {
        if (
            !long.TryParse(svixTimestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            // Strict replay window: anything older or further ahead than five minutes is refused.
            || Math.Abs(now.ToUnixTimeSeconds() - seconds) > TimestampToleranceSeconds
        )
        {
            return false;
        }

        // Svix signs "{id}.{timestamp}.{raw body}" as bytes: the body is never re-encoded.
        var prefix = Encoding.UTF8.GetBytes($"{svixId}.{svixTimestamp}.");
        var signed = new byte[prefix.Length + rawBody.Length];
        prefix.CopyTo(signed, 0);
        rawBody.Span.CopyTo(signed.AsSpan(prefix.Length));
        var expected = HMACSHA256.HashData(key, signed);
        // The header carries space-separated "v1,<base64>" entries; any match authenticates.
        foreach (var entry in svixSignature.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var comma = entry.IndexOf(',');
            if (comma <= 0 || !entry.AsSpan(0, comma).Equals("v1", StringComparison.Ordinal))
            {
                continue;
            }

            byte[] candidate;
            try
            {
                candidate = Convert.FromBase64String(entry[(comma + 1)..]);
            }
            catch (FormatException)
            {
                continue;
            }

            if (
                candidate.Length == expected.Length
                && CryptographicOperations.FixedTimeEquals(expected, candidate)
            )
            {
                return true;
            }
        }

        return false;
    }

    private static Guid? MessageId(JsonElement data)
    {
        if (!data.TryGetProperty("tags", out var tags))
        {
            return null;
        }

        string? raw = null;
        if (tags.ValueKind == JsonValueKind.Object)
        {
            raw = String(tags, MessageTag);
        }
        else if (tags.ValueKind == JsonValueKind.Array)
        {
            foreach (var tag in tags.EnumerateArray())
            {
                if (
                    tag.ValueKind == JsonValueKind.Object
                    && string.Equals(String(tag, "name"), MessageTag, StringComparison.Ordinal)
                )
                {
                    raw = String(tag, "value");
                }
            }
        }

        return Guid.TryParse(raw, out var id) ? id : null;
    }

    private static string? Recipient(JsonElement data)
    {
        if (!data.TryGetProperty("to", out var to))
        {
            return null;
        }

        if (to.ValueKind == JsonValueKind.String)
        {
            return to.GetString();
        }

        if (to.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in to.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    return item.GetString();
                }
            }
        }

        return null;
    }

    private DateTimeOffset? EventTime(JsonElement payload, JsonElement data)
    {
        foreach (var (element, name) in new[] { (payload, "created_at"), (data, "created_at") })
        {
            var value = String(element, name);
            if (value is null)
            {
                continue;
            }

            return DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var parsed
            )
                ? parsed
                : null;
        }

        return clock.GetUtcNow();
    }

    // One signing candidate per scope: the platform secret (null organization) plus every active
    // stored organization secret. Each Resend account signs with its own endpoint secret, and the
    // matched scope decides which outbox rows the callback may update.
    private sealed record SigningCandidate(Guid? OrganizationId, byte[] Key);

    private async Task<(
        List<SigningCandidate> Candidates,
        HashSet<Guid> StoredOrganizations
    )> SigningKeysAsync(CancellationToken ct)
    {
        var candidates = new List<SigningCandidate>();
        var storedOrganizations = new HashSet<Guid>();
        if (TryDecodeSvixSecret(configuration["Resend:WebhookSigningSecret"], out var platform))
        {
            candidates.Add(new SigningCandidate(null, platform));
        }

        if (webhookSecrets is not null)
        {
            foreach (var entry in await webhookSecrets.LoadAsync(ct))
            {
                storedOrganizations.Add(entry.OrganizationId);
                if (
                    entry.Secret is { } secret
                    && TryDecodeSvixSecret(secret, out var stored)
                    && !candidates.Any(x => x.Key.AsSpan().SequenceEqual(stored))
                )
                {
                    candidates.Add(new SigningCandidate(entry.OrganizationId, stored));
                }
            }
        }

        return (candidates, storedOrganizations);
    }

    public async Task<int> ReceiveAsync(
        string? svixId,
        string? svixTimestamp,
        string? svixSignature,
        byte[] rawBody,
        CancellationToken ct
    )
    {
        var (candidates, storedOrganizations) = await SigningKeysAsync(ct);
        if (candidates.Count == 0)
        {
            return 503;
        }

        if (
            string.IsNullOrWhiteSpace(svixId)
            || string.IsNullOrWhiteSpace(svixTimestamp)
            || string.IsNullOrWhiteSpace(svixSignature)
        )
        {
            return 401;
        }

        var matched = Authenticate(candidates, rawBody, svixId, svixTimestamp, svixSignature);
        if (matched is null)
        {
            return 401;
        }

        // Only now, with the signature proven over these exact bytes, is the body parsed as JSON.
        if (!TryReadDeliveryEvent(rawBody, out var delivery, out var earlyStatus))
        {
            return earlyStatus;
        }

        await using var connection = await source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var receiptStatus = await RecordReceiptAsync(connection, transaction, matched, svixId, rawBody, ct);
        if (receiptStatus is { } status)
        {
            return status;
        }

        await ApplyDeliveryAsync(connection, transaction, matched, storedOrganizations, delivery, ct);
        await transaction.CommitAsync(ct);
        return 200;
    }

    // The scope that authenticated decides which outbox rows may be updated: a stored
    // organization secret only its own organization's rows, the platform secret only rows
    // of organizations without a stored Resend account (the platform-sent ones).
    private SigningCandidate? Authenticate(
        List<SigningCandidate> candidates,
        byte[] rawBody,
        string svixId,
        string svixTimestamp,
        string svixSignature
    )
    {
        var now = clock.GetUtcNow();
        foreach (var candidate in candidates)
        {
            if (Authentic(rawBody, svixId, svixTimestamp, svixSignature, candidate.Key, now))
            {
                return candidate;
            }
        }

        return null;
    }

    // Returns the event to apply, or the HTTP status to answer instead (200 for events that
    // change nothing here, 400 for a signed but malformed envelope).
    private bool TryReadDeliveryEvent(
        byte[] rawBody,
        [NotNullWhen(true)] out DeliveryEvent? delivery,
        out int status
    )
    {
        delivery = null;
        status = 200;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(rawBody);
        }
        catch (JsonException)
        {
            status = 400;
            return false;
        }

        using (document)
        {
            var payload = document.RootElement;
            if (payload.ValueKind != JsonValueKind.Object)
            {
                status = 400;
                return false;
            }

            var type = String(payload, "type");
            var terminalFailure = type is "email.bounced" or "email.complained";
            if (type != "email.delivered" && !terminalFailure)
            {
                return false; // Opens, clicks and delays change nothing here and never trigger a resend.
            }

            if (!payload.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            {
                status = 400;
                return false;
            }

            if (MessageId(data) is not { } messageId)
            {
                return false; // Other applications may share this Resend account.
            }

            var recipient = Recipient(data);
            if (string.IsNullOrWhiteSpace(recipient))
            {
                status = 400;
                return false;
            }

            var at = EventTime(payload, data);
            if (at is null)
            {
                status = 400;
                return false;
            }

            delivery = new DeliveryEvent(type, terminalFailure, messageId, recipient, at.Value);
            return true;
        }
    }

    // Replay receipts are namespaced by the authenticated scope: the same svix-id arriving
    // under another account's secret is a different receipt, never a replay of this one.
    // Returns the HTTP status for an already-seen receipt, or null when the receipt is new.
    private async Task<int?> RecordReceiptAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        SigningCandidate matched,
        string svixId,
        byte[] rawBody,
        CancellationToken ct
    )
    {
        var scopeName = matched.OrganizationId?.ToString("N") ?? "platform";
        var tokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{scopeName}:{svixId}")));
        var payloadHash = Convert.ToHexString(SHA256.HashData(rawBody));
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
            if (await receipt.ExecuteNonQueryAsync(ct) == 1)
            {
                return null;
            }
        }

        await using var existing = new NpgsqlCommand(
            "SELECT \"PayloadHash\" FROM communications.webhook_receipts WHERE \"TokenHash\" = $1",
            connection,
            transaction
        );
        existing.Parameters.AddWithValue(tokenHash);
        return (string?)await existing.ExecuteScalarAsync(ct) == payloadHash ? 200 : 401;
    }

    private async Task ApplyDeliveryAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        SigningCandidate matched,
        HashSet<Guid> storedOrganizations,
        DeliveryEvent delivery,
        CancellationToken ct
    )
    {
        // The row lookup and every update stay inside the authenticated scope: an organization
        // secret can only touch its own rows, the platform secret only platform-sent rows.
        object scopeParameter = matched.OrganizationId is { } boundOrganization
            ? boundOrganization
            : storedOrganizations.ToArray();
        var status = await FindMessageStatusAsync(
            connection,
            transaction,
            delivery,
            matched,
            scopeParameter,
            ct
        );
        if (
            status
            is (int)OutboxMessageStatus.Accepted
                or (int)OutboxMessageStatus.Unknown
                or (int)OutboxMessageStatus.Processing
        )
        {
            await MarkDeliveredAsync(connection, transaction, delivery, matched, scopeParameter, ct);
        }
        else if (status == (int)OutboxMessageStatus.Delivered && delivery.TerminalFailure)
        {
            // A complaint or late bounce after delivery keeps the delivery evidence
            // (DeliveredAt stays) and records the terminal signal in LastError.
            await NoteTerminalFailureAsync(connection, transaction, delivery, matched, scopeParameter, ct);
        }
    }

    private async Task<int?> FindMessageStatusAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        DeliveryEvent delivery,
        SigningCandidate matched,
        object scopeParameter,
        CancellationToken ct
    )
    {
        await using var find = new NpgsqlCommand(
            $"""
            SELECT "Status" FROM communications.outbox_messages
            WHERE "Id" = $1 AND "Channel" = 'email'
            AND (lower("Recipient") = lower($2) OR "Recipient" = $4)
            AND "CreatedAt" <= $3 AND {ScopePredicate(matched, 5)} FOR UPDATE
            """,
            connection,
            transaction
        );
        find.Parameters.AddWithValue(delivery.MessageId);
        find.Parameters.AddWithValue(delivery.Recipient);
        find.Parameters.AddWithValue(delivery.At);
        find.Parameters.AddWithValue(
            ErasedRecipient.Fingerprint(delivery.MessageId, delivery.Recipient, configuration) ?? ""
        );
        find.Parameters.AddWithValue(scopeParameter);
        return (int?)await find.ExecuteScalarAsync(ct);
    }

    private static async Task MarkDeliveredAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        DeliveryEvent delivery,
        SigningCandidate matched,
        object scopeParameter,
        CancellationToken ct
    )
    {
        await using var update = new NpgsqlCommand(
            $"""
            UPDATE communications.outbox_messages SET "Status" = $2,
            "DeliveredAt" = $3, "LastError" = $4, "AcceptedAt" = COALESCE("AcceptedAt", $5),
            "FailedAt" = CASE WHEN $6 THEN $5 ELSE "FailedAt" END
            WHERE "Id" = $1 AND {ScopePredicate(matched, 7)}
            """,
            connection,
            transaction
        );
        update.Parameters.AddWithValue(delivery.MessageId);
        update.Parameters.AddWithValue(
            (int)(delivery.TerminalFailure ? OutboxMessageStatus.Failed : OutboxMessageStatus.Delivered)
        );
        update.Parameters.AddWithValue(
            NpgsqlTypes.NpgsqlDbType.TimestampTz,
            delivery.TerminalFailure ? DBNull.Value : delivery.At
        );
        update.Parameters.AddWithValue(
            NpgsqlTypes.NpgsqlDbType.Text,
            delivery.TerminalFailure ? FailureCode(delivery.Type) : DBNull.Value
        );
        update.Parameters.AddWithValue(delivery.At);
        update.Parameters.AddWithValue(delivery.TerminalFailure);
        update.Parameters.AddWithValue(scopeParameter);
        await update.ExecuteNonQueryAsync(ct);
    }

    private static async Task NoteTerminalFailureAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        DeliveryEvent delivery,
        SigningCandidate matched,
        object scopeParameter,
        CancellationToken ct
    )
    {
        await using var note = new NpgsqlCommand(
            $"""
            UPDATE communications.outbox_messages SET "LastError" = $2
            WHERE "Id" = $1 AND "Status" = $3 AND {ScopePredicate(matched, 4)}
            """,
            connection,
            transaction
        );
        note.Parameters.AddWithValue(delivery.MessageId);
        note.Parameters.AddWithValue(FailureCode(delivery.Type));
        note.Parameters.AddWithValue((int)OutboxMessageStatus.Delivered);
        note.Parameters.AddWithValue(scopeParameter);
        await note.ExecuteNonQueryAsync(ct);
    }

    private static string ScopePredicate(SigningCandidate matched, int index)
    {
        return matched.OrganizationId is not null
            ? $"\"OrganizationId\" = ${index}"
            : $"\"OrganizationId\" <> ALL(${index})";
    }

    private sealed record DeliveryEvent(
        string? Type,
        bool TerminalFailure,
        Guid MessageId,
        string Recipient,
        DateTimeOffset At
    );

    private static string FailureCode(string? type)
    {
        return type == "email.complained" ? "resend_email_complained" : "resend_email_bounced";
    }
}
