using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace GabineteFlow.Communications;

/// <summary>Barriers between a due message and the provider, besides credits and the recipient cooldown:
/// <list type="bullet">
/// <item>allowed recipients — while restricted (the default), only listed numbers/addresses receive anything;</item>
/// <item>daily limits per organization and for the whole platform, per channel (SMS in credits, email in messages);</item>
/// <item>circuit breaker — after consecutive provider failures nothing is sent to it for a while.</item>
/// </list>
/// Counters live in PostgreSQL and change atomically, so they hold across instances.</summary>
internal interface ISendSafeguards
{
    bool RecipientAllowed(string channel, string recipient);

    /// <summary>When the provider of this channel may be tried again; null when it is not blocked.</summary>
    Task<DateTimeOffset?> BlockedUntilAsync(string channel, CancellationToken ct);

    /// <summary>True when a single message's units can never fit in the configured daily limit.</summary>
    bool ExceedsDailyLimit(string channel, int units)
    {
        return false;
    }

    /// <summary>Counts the message in today's limits of its organization and of the platform, all or nothing.
    /// A retry reuses only a reservation for the same day and number of units.</summary>
    Task<bool> TryConsumeQuotaAsync(
        Guid organizationId,
        Guid messageId,
        string channel,
        int units,
        CancellationToken ct
    );

    Task ReleaseAsync(Guid organizationId, Guid messageId, string channel, CancellationToken ct);

    Task RecordOutcomeAsync(string channel, DeliveryOutcome outcome, CancellationToken ct);
}

internal sealed record SendLimits(
    int SmsCreditsPerOrganizationPerDay,
    int EmailsPerOrganizationPerDay,
    int SmsCreditsPlatformPerDay,
    int EmailsPlatformPerDay,
    int FailuresBeforeBlocking,
    TimeSpan BlockFor
)
{
    public static SendLimits From(IConfiguration configuration)
    {
        int Value(string key, int fallback)
        {
            return int.TryParse(configuration[$"Communications:Limits:{key}"], out var value) && value >= 0
                ? value
                : fallback;
        }

        return new SendLimits(
            // A missing/invalid budget must never authorize spending by a guessed default.
            Value("SmsCreditsPerOrganizationPerDay", 0),
            Value("EmailsPerOrganizationPerDay", 0),
            Value("SmsCreditsPlatformPerDay", 0),
            Value("EmailsPlatformPerDay", 0),
            Math.Max(1, Value("ProviderFailuresBeforeBlocking", 5)),
            TimeSpan.FromMinutes(Math.Max(1, Value("ProviderBlockMinutes", 15)))
        );
    }

    public SendLimits ForPortalEmail()
    {
        // The portal charges the same atomic counters as the outbox, with a lower admission ceiling.
        return this with
        {
            EmailsPerOrganizationPerDay = EmailsPerOrganizationPerDay / 2,
            EmailsPlatformPerDay = EmailsPlatformPerDay / 2,
        };
    }

    public (int Organization, int Platform) For(string channel)
    {
        return channel == "sms"
            ? (SmsCreditsPerOrganizationPerDay, SmsCreditsPlatformPerDay)
            : (EmailsPerOrganizationPerDay, EmailsPlatformPerDay);
    }
}

internal sealed class SendSafeguards(
    NpgsqlDataSource dataSource,
    IConfiguration configuration,
    TimeProvider clock,
    bool usePortalEmailBudget = false
) : ISendSafeguards
{
    private const string Quotas = "communications.send_quotas";
    private const string Usage = "communications.send_quota_usage";
    private const string Health = "communications.provider_health";

    private SendLimits limits
    {
        get
        {
            var configuredLimits = SendLimits.From(configuration);
            return usePortalEmailBudget ? configuredLimits.ForPortalEmail() : configuredLimits;
        }
    }

    // Restricted unless explicitly opened: a first launch or the sandbox only reaches listed recipients.
    private readonly bool restricted = !string.Equals(
        configuration["Communications:RestrictRecipients"],
        "false",
        StringComparison.OrdinalIgnoreCase
    );

    private readonly HashSet<string> allowed = configuration
        .GetSection("Communications:AllowedRecipients")
        .GetChildren()
        .Select(x => x.Value)
        .OfType<string>()
        .SelectMany(Normalized)
        .ToHashSet(StringComparer.Ordinal);

    public bool RecipientAllowed(string channel, string recipient)
    {
        return !restricted || Normalized(recipient, channel).Any(allowed.Contains);
    }

    public async Task<DateTimeOffset?> BlockedUntilAsync(string channel, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand(
            $"""SELECT "OpenUntil" FROM {Health} WHERE "Channel" = $1"""
        );
        command.Parameters.Add(new NpgsqlParameter { Value = channel });
        var until = await command.ExecuteScalarAsync(ct) is DateTime value
            ? new DateTimeOffset(value, TimeSpan.Zero)
            : (DateTimeOffset?)null;
        return until > clock.GetUtcNow() ? until : null;
    }

    public bool ExceedsDailyLimit(string channel, int units)
    {
        var (organizationLimit, platformLimit) = limits.For(channel);
        return units > organizationLimit || units > platformLimit;
    }

    public async Task<bool> TryConsumeQuotaAsync(
        Guid organizationId,
        Guid messageId,
        string channel,
        int units,
        CancellationToken ct
    )
    {
        var (organizationLimit, platformLimit) = limits.For(channel);
        if (units <= 0 || units > organizationLimit || units > platformLimit)
        {
            return false;
        }

        var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        while (!await InsertQuotaReservationAsync(transaction, messageId, day, units, ct))
        {
            var previous = await LockQuotaReservationAsync(transaction, messageId, ct);
            if (previous is null)
            {
                continue; // A concurrent release removed the conflicting row.
            }

            if (previous.Value.Units is null)
            {
                return false; // The original debit of a legacy reservation cannot be reconstructed.
            }

            if (previous.Value == (day, units))
            {
                return true;
            }

            await using var release = new NpgsqlCommand(ReleaseQuotaSql, connection, transaction);
            release.Parameters.AddRange(ReleaseParameters(organizationId, messageId, channel));
            await release.ExecuteNonQueryAsync(ct);
        }

        if (
            !await AddAsync(
                connection,
                transaction,
                organizationId,
                channel,
                day,
                units,
                organizationLimit,
                ct
            ) || !await AddAsync(connection, transaction, Guid.Empty, channel, day, units, platformLimit, ct)
        )
        {
            return false;
        }

        await transaction.CommitAsync(ct);
        return true;
    }

    private static async Task<bool> InsertQuotaReservationAsync(
        NpgsqlTransaction transaction,
        Guid messageId,
        DateOnly day,
        int units,
        CancellationToken ct
    )
    {
        await using var command = new NpgsqlCommand(
            $"""INSERT INTO {Usage} ("MessageId", "Day", "Units") VALUES ($1, $2, $3) ON CONFLICT DO NOTHING""",
            transaction.Connection,
            transaction
        );
        command.Parameters.Add(new NpgsqlParameter { Value = messageId });
        command.Parameters.Add(new NpgsqlParameter { Value = day });
        command.Parameters.Add(new NpgsqlParameter { Value = units });
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    private static async Task<(DateOnly Day, int? Units)?> LockQuotaReservationAsync(
        NpgsqlTransaction transaction,
        Guid messageId,
        CancellationToken ct
    )
    {
        await using var command = new NpgsqlCommand(
            $"""SELECT "Day", "Units" FROM {Usage} WHERE "MessageId" = $1 FOR UPDATE""",
            transaction.Connection,
            transaction
        );
        command.Parameters.Add(new NpgsqlParameter { Value = messageId });
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        return (reader.GetFieldValue<DateOnly>(0), reader.IsDBNull(1) ? null : reader.GetInt32(1));
    }

    // Keep the organization-to-platform lock order used by TryConsumeQuotaAsync.
    private const string ReleaseQuotaSql = """
        WITH removed AS (
            DELETE FROM communications.send_quota_usage
            WHERE "MessageId" = @messageId AND "Units" IS NOT NULL
            RETURNING "Day", "Units"
        ), organization AS (
            UPDATE communications.send_quotas AS q SET "Used" = q."Used" - removed."Units"
            FROM removed
            WHERE q."Day" = removed."Day" AND q."Channel" = @channel AND q."Scope" = @organizationId
            RETURNING q."Day"
        )
        UPDATE communications.send_quotas AS q SET "Used" = q."Used" - removed."Units"
        FROM removed JOIN organization ON organization."Day" = removed."Day"
        WHERE q."Day" = removed."Day"
          AND q."Channel" = @channel
          AND q."Scope" = '00000000-0000-0000-0000-000000000000'
        """;

    private static NpgsqlParameter[] ReleaseParameters(Guid organizationId, Guid messageId, string channel)
    {
        return
        [
            new NpgsqlParameter("organizationId", organizationId),
            new NpgsqlParameter("messageId", messageId),
            new NpgsqlParameter("channel", channel),
        ];
    }

    public async Task ReleaseAsync(Guid organizationId, Guid messageId, string channel, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand(ReleaseQuotaSql);
        command.Parameters.AddRange(ReleaseParameters(organizationId, messageId, channel));
        await command.ExecuteNonQueryAsync(ct);
    }

    // Dispatch calls this in the transaction that relinquishes Processing. Pending cannot be claimed
    // again until its previous quota is released. Legacy rows have no trustworthy amount.
    internal static Task<int> ReleaseQuotaAsync(DbContext db, OutboxMessage message, CancellationToken ct)
    {
        return db.Database.ExecuteSqlRawAsync(
            ReleaseQuotaSql,
            ReleaseParameters(message.OrganizationId, message.Id, message.Channel),
            ct
        );
    }

    public async Task RecordOutcomeAsync(string channel, DeliveryOutcome outcome, CancellationToken ct)
    {
        // An answer (accepted or refused) shows the provider works; silence or ambiguity counts against it.
        var failed = outcome is DeliveryOutcome.Unknown or DeliveryOutcome.NotAttempted;
        var now = clock.GetUtcNow();
        await using var command = dataSource.CreateCommand(
            failed
                ? $"""
                INSERT INTO {Health} ("Channel", "ConsecutiveFailures", "OpenUntil", "UpdatedAt")
                VALUES ($1, 1, CASE WHEN 1 >= $2 THEN $3 END, $4)
                ON CONFLICT ("Channel") DO UPDATE SET
                  "ConsecutiveFailures" = {Health}."ConsecutiveFailures" + 1,
                  "OpenUntil" = CASE WHEN {Health}."ConsecutiveFailures" + 1 >= $2 THEN $3 ELSE {Health}."OpenUntil" END,
                  "UpdatedAt" = $4
                """
                : $"""
                INSERT INTO {Health} ("Channel", "ConsecutiveFailures", "OpenUntil", "UpdatedAt") VALUES ($1, 0, NULL, $4)
                ON CONFLICT ("Channel") DO UPDATE SET "ConsecutiveFailures" = 0, "OpenUntil" = NULL, "UpdatedAt" = $4
                """
        );
        command.Parameters.Add(new NpgsqlParameter { Value = channel });
        command.Parameters.Add(new NpgsqlParameter { Value = limits.FailuresBeforeBlocking });
        command.Parameters.Add(new NpgsqlParameter { Value = now + limits.BlockFor });
        command.Parameters.Add(new NpgsqlParameter { Value = now });
        await command.ExecuteNonQueryAsync(ct);
    }

    // Adds the units only while they fit under the limit; a limit of 0 blocks the channel.
    private static async Task<bool> AddAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid scope,
        string channel,
        DateOnly day,
        int units,
        int limit,
        CancellationToken ct
    )
    {
        await using var command = new NpgsqlCommand(
            $"""
            INSERT INTO {Quotas} ("Scope", "Channel", "Day", "Used") VALUES ($1, $2, $3, $4)
            ON CONFLICT ("Scope", "Channel", "Day") DO UPDATE SET "Used" = {Quotas}."Used" + $4
            WHERE {Quotas}."Used" <= $5 - $4
            """,
            connection,
            transaction
        );
        command.Parameters.Add(new NpgsqlParameter { Value = scope });
        command.Parameters.Add(new NpgsqlParameter { Value = channel });
        command.Parameters.Add(new NpgsqlParameter { Value = day });
        command.Parameters.Add(new NpgsqlParameter { Value = units });
        command.Parameters.Add(new NpgsqlParameter { Value = limit });
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    // Entries of the list may be numbers or addresses; each is kept in the form its channel normalizes to.
    private static IEnumerable<string> Normalized(string value)
    {
        return Normalized(value, "sms").Concat(Normalized(value, "email"));
    }

    private static IEnumerable<string> Normalized(string value, string channel)
    {
        string? normalized;
        try
        {
            normalized = channel + ":" + RecipientGuard.NormalizeRecipient(channel, value);
        }
        catch (ArgumentException)
        {
            normalized = null;
        }

        return normalized is null ? [] : [normalized];
    }
}
