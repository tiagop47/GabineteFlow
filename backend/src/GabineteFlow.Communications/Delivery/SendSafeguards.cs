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

    /// <summary>Counts the message in today's limits of its organization and of the platform, all or nothing.
    /// True also when this message was already counted (a retry).</summary>
    Task<bool> TryConsumeQuotaAsync(
        Guid organizationId,
        Guid messageId,
        string channel,
        int units,
        CancellationToken ct
    );

    /// <summary>Returns the units of one message to both limits, when it will never reach the provider.
    /// Idempotent: without a usage row nothing changes.</summary>
    Task ReleaseAsync(Guid organizationId, Guid messageId, string channel, int units, CancellationToken ct);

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
        int Value(string key, int fallback) =>
            int.TryParse(configuration[$"Communications:Limits:{key}"], out var value) && value >= 0
                ? value
                : fallback;

        return new(
            // A missing/invalid budget must never authorize spending by a guessed default.
            Value("SmsCreditsPerOrganizationPerDay", 0),
            Value("EmailsPerOrganizationPerDay", 0),
            Value("SmsCreditsPlatformPerDay", 0),
            Value("EmailsPlatformPerDay", 0),
            Math.Max(1, Value("ProviderFailuresBeforeBlocking", 5)),
            TimeSpan.FromMinutes(Math.Max(1, Value("ProviderBlockMinutes", 15)))
        );
    }

    public (int Organization, int Platform) For(string channel) =>
        channel == "sms"
            ? (SmsCreditsPerOrganizationPerDay, SmsCreditsPlatformPerDay)
            : (EmailsPerOrganizationPerDay, EmailsPlatformPerDay);
}

internal sealed class SendSafeguards(
    NpgsqlDataSource dataSource,
    IConfiguration configuration,
    TimeProvider clock
) : ISendSafeguards
{
    private const string Quotas = "communications.send_quotas";
    private const string Usage = "communications.send_quota_usage";
    private const string Health = "communications.provider_health";

    private SendLimits limits => SendLimits.From(configuration);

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

    public bool RecipientAllowed(string channel, string recipient) =>
        !restricted || Normalized(recipient, channel).Any(allowed.Contains);

    public async Task<DateTimeOffset?> BlockedUntilAsync(string channel, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand(
            $"""SELECT "OpenUntil" FROM {Health} WHERE "Channel" = $1"""
        );
        command.Parameters.Add(new() { Value = channel });
        var until = await command.ExecuteScalarAsync(ct) is DateTime value
            ? new DateTimeOffset(value, TimeSpan.Zero)
            : (DateTimeOffset?)null;
        return until > clock.GetUtcNow() ? until : null;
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
        var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        await using (
            var counted = new NpgsqlCommand(
                $"""INSERT INTO {Usage} ("MessageId", "Day") VALUES ($1, $2) ON CONFLICT DO NOTHING""",
                connection,
                transaction
            )
        )
        {
            counted.Parameters.Add(new() { Value = messageId });
            counted.Parameters.Add(new() { Value = day });
            if (await counted.ExecuteNonQueryAsync(ct) == 0)
                return true; // already counted by an earlier attempt of this message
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
            await transaction.RollbackAsync(ct);
            return false;
        }

        await transaction.CommitAsync(ct);
        return true;
    }

    public async Task ReleaseAsync(
        Guid organizationId,
        Guid messageId,
        string channel,
        int units,
        CancellationToken ct
    )
    {
        // Delete first and only then give the units back, in one statement: a retry of the same terminal
        // message finds no row and cannot inflate the remaining budget.
        await using var command = dataSource.CreateCommand(
            $"""
            WITH removed AS (
                DELETE FROM {Usage} WHERE "MessageId" = $1 RETURNING "Day"
            )
            UPDATE {Quotas} SET "Used" = GREATEST(0, "Used" - $4::int)
            WHERE "Day" = (SELECT "Day" FROM removed)
              AND "Channel" = $2
              AND ("Scope" = $3 OR "Scope" = '00000000-0000-0000-0000-000000000000')
            """
        );
        command.Parameters.Add(new() { Value = messageId });
        command.Parameters.Add(new() { Value = channel });
        command.Parameters.Add(new() { Value = organizationId });
        command.Parameters.Add(new() { Value = units });
        await command.ExecuteNonQueryAsync(ct);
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
        command.Parameters.Add(new() { Value = channel });
        command.Parameters.Add(new() { Value = limits.FailuresBeforeBlocking });
        command.Parameters.Add(new() { Value = now + limits.BlockFor });
        command.Parameters.Add(new() { Value = now });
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
        if (units > limit)
            return false;
        await using var command = new NpgsqlCommand(
            $"""
            INSERT INTO {Quotas} ("Scope", "Channel", "Day", "Used") VALUES ($1, $2, $3, $4)
            ON CONFLICT ("Scope", "Channel", "Day") DO UPDATE SET "Used" = {Quotas}."Used" + $4
            WHERE {Quotas}."Used" + $4 <= $5
            """,
            connection,
            transaction
        );
        command.Parameters.Add(new() { Value = scope });
        command.Parameters.Add(new() { Value = channel });
        command.Parameters.Add(new() { Value = day });
        command.Parameters.Add(new() { Value = units });
        command.Parameters.Add(new() { Value = limit });
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    // Entries of the list may be numbers or addresses; each is kept in the form its channel normalizes to.
    private static IEnumerable<string> Normalized(string value) =>
        Normalized(value, "sms").Concat(Normalized(value, "email"));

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
