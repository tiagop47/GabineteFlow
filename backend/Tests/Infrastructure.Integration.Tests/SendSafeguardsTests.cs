using GabineteFlow.Communications;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

// Allowed recipients, daily limits and the provider circuit breaker on PostgreSQL, as concurrent instances use them.
public sealed class SendSafeguardsTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private NpgsqlDataSource? source;

    private SendSafeguards Safeguards(params (string Key, string Value)[] settings)
    {
        return new SendSafeguards(
            // The recipient rules never touch the database; without a test server they still run.
            source ??= NpgsqlDataSource.Create(fixture.Connection is { Length: > 0 } c ? c : "Host=unused"),
            new ConfigurationBuilder()
                .AddInMemoryCollection(
                    settings.Select(x => new KeyValuePair<string, string?>(x.Key, x.Value))
                )
                .Build(),
            TimeProvider.System
        );
    }

    [Fact]
    public void Only_listed_recipients_are_reachable_until_the_restriction_is_lifted()
    {
        var unset = Safeguards();
        Assert.False(unset.RecipientAllowed("sms", "+351912345678"));
        Assert.False(unset.RecipientAllowed("email", "ana@example.invalid"));

        var listed = Safeguards(
            ("Communications:AllowedRecipients:0", "+351 912 345 678"),
            ("Communications:AllowedRecipients:1", "Ana@Example.invalid"),
            ("Communications:AllowedRecipients:2", "not a contact")
        );
        Assert.True(listed.RecipientAllowed("sms", "00351912345678"));
        Assert.True(listed.RecipientAllowed("email", "ana@example.invalid"));
        Assert.False(listed.RecipientAllowed("sms", "+351912345679"));
        // A listed number is not an email address and vice versa.
        Assert.False(listed.RecipientAllowed("email", "+351912345678"));
        Assert.False(listed.RecipientAllowed("sms", "912345678"));

        Assert.True(
            Safeguards(("Communications:RestrictRecipients", "false"))
                .RecipientAllowed("sms", "+351912345679")
        );
    }

    [Fact]
    public void ExceedsDailyLimit_flags_single_message_above_org_or_platform_limit()
    {
        var guard = Safeguards(
            ("Communications:Limits:SmsCreditsPerOrganizationPerDay", "5"),
            ("Communications:Limits:SmsCreditsPlatformPerDay", "10")
        );
        Assert.False(guard.ExceedsDailyLimit("sms", 5));
        Assert.True(guard.ExceedsDailyLimit("sms", 6));

        var platformCapped = Safeguards(
            ("Communications:Limits:SmsCreditsPerOrganizationPerDay", "10"),
            ("Communications:Limits:SmsCreditsPlatformPerDay", "4")
        );
        Assert.False(platformCapped.ExceedsDailyLimit("sms", 4));
        Assert.True(platformCapped.ExceedsDailyLimit("sms", 5));
    }

    [PostgresFact]
    public async Task Quota_refuses_a_reservation_that_would_overflow_the_daily_total()
    {
        await using var db = NpgsqlDataSource.Create(fixture.Connection);
        var limits = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Communications:Limits:SmsCreditsPerOrganizationPerDay"] = "2147483647",
                    ["Communications:Limits:SmsCreditsPlatformPerDay"] = "2147483647",
                }
            )
            .Build();
        var guard = new SendSafeguards(
            db,
            limits,
            new QuotaClock { Now = new DateTimeOffset(2032, 2, 1, 0, 0, 0, TimeSpan.Zero) }
        );
        var organization = Guid.NewGuid();
        Assert.True(await guard.TryConsumeQuotaAsync(organization, Guid.NewGuid(), "sms", 1, default));
        Assert.False(
            await guard.TryConsumeQuotaAsync(organization, Guid.NewGuid(), "sms", int.MaxValue, default)
        );
        Assert.True(
            await guard.TryConsumeQuotaAsync(organization, Guid.NewGuid(), "sms", int.MaxValue - 1, default)
        );
        Assert.False(await guard.TryConsumeQuotaAsync(organization, Guid.NewGuid(), "sms", 1, default));
    }

    [PostgresFact]
    public async Task Concurrent_instances_never_exceed_the_daily_limits_and_retries_count_once()
    {
        var limits = new[]
        {
            ("Communications:Limits:SmsCreditsPerOrganizationPerDay", "5"),
            ("Communications:Limits:SmsCreditsPlatformPerDay", "7"),
        };
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        var messages = Enumerable.Range(0, 20).Select(_ => Guid.NewGuid()).ToArray();
        var granted = await Task.WhenAll(
            messages.Select(id => Safeguards(limits).TryConsumeQuotaAsync(first, id, "sms", 1, default))
        );
        Assert.Equal(5, granted.Count(x => x));

        // A retry of a counted message passes without using the limit again.
        var counted = messages[Array.IndexOf(granted, true)];
        Assert.True(await Safeguards(limits).TryConsumeQuotaAsync(first, counted, "sms", 1, default));

        // The platform ceiling holds across organizations: only 2 of the 7 credits are left, which also shows the
        // 15 refused attempts above took nothing from the platform counter (all or nothing).
        var others = await Task.WhenAll(
            Enumerable
                .Range(0, 10)
                .Select(_ =>
                    Safeguards(limits).TryConsumeQuotaAsync(second, Guid.NewGuid(), "sms", 1, default)
                )
        );
        Assert.Equal(2, others.Count(x => x));
        Assert.False(
            await Safeguards(limits).TryConsumeQuotaAsync(second, Guid.NewGuid(), "sms", 1, default)
        );

        // Email has its own limits; 0 closes a channel.
        Assert.False(
            await Safeguards(("Communications:Limits:EmailsPerOrganizationPerDay", "0"))
                .TryConsumeQuotaAsync(first, Guid.NewGuid(), "email", 1, default)
        );
        Assert.False(await Safeguards().TryConsumeQuotaAsync(first, Guid.NewGuid(), "email", 1, default));
        Assert.False(await Safeguards().TryConsumeQuotaAsync(first, Guid.NewGuid(), "sms", 1, default));
        Assert.True(
            await Safeguards(
                    ("Communications:Limits:EmailsPerOrganizationPerDay", "5"),
                    ("Communications:Limits:EmailsPlatformPerDay", "5")
                )
                .TryConsumeQuotaAsync(first, Guid.NewGuid(), "email", 1, default)
        );
    }

    [PostgresFact]
    public async Task Concurrent_quota_release_uses_original_units_and_keeps_legacy_usage()
    {
        var organization = Guid.NewGuid();
        var known = Guid.NewGuid();
        var legacy = Guid.NewGuid();
        var guard = Safeguards(
            ("Communications:Limits:SmsCreditsPerOrganizationPerDay", "10"),
            ("Communications:Limits:SmsCreditsPlatformPerDay", "1000")
        );
        Assert.True(await guard.TryConsumeQuotaAsync(organization, known, "sms", 3, default));
        Assert.True(await guard.TryConsumeQuotaAsync(organization, legacy, "sms", 7, default));
        await using var makeLegacy = source!.CreateCommand(
            """UPDATE communications.send_quota_usage SET "Units" = NULL WHERE "MessageId" = $1"""
        );
        makeLegacy.Parameters.Add(new NpgsqlParameter { Value = legacy });
        Assert.Equal(1, await makeLegacy.ExecuteNonQueryAsync());
        Assert.False(await guard.TryConsumeQuotaAsync(organization, known, "sms", 8, default));
        Assert.False(await guard.TryConsumeQuotaAsync(organization, legacy, "sms", 7, default));

        await Task.WhenAll(
            guard.ReleaseAsync(organization, known, "sms", default),
            guard.ReleaseAsync(organization, known, "sms", default),
            guard.ReleaseAsync(organization, legacy, "sms", default)
        );

        Assert.False(await guard.TryConsumeQuotaAsync(organization, Guid.NewGuid(), "sms", 4, default));
        Assert.True(await guard.TryConsumeQuotaAsync(organization, Guid.NewGuid(), "sms", 3, default));
        await using var usage = source.CreateCommand(
            """SELECT "MessageId" FROM communications.send_quota_usage WHERE "MessageId" IN ($1, $2)"""
        );
        usage.Parameters.Add(new NpgsqlParameter { Value = known });
        usage.Parameters.Add(new NpgsqlParameter { Value = legacy });
        Assert.Equal(legacy, await usage.ExecuteScalarAsync());
    }

    [PostgresFact]
    public async Task A_new_utc_day_rebooks_the_retry_and_releases_the_old_day()
    {
        var first = Guid.NewGuid();
        var message = Guid.NewGuid();
        await using var db = NpgsqlDataSource.Create(fixture.Connection);
        var limits = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Communications:Limits:SmsCreditsPerOrganizationPerDay"] = "5",
                    ["Communications:Limits:SmsCreditsPlatformPerDay"] = "5",
                }
            )
            .Build();
        var clock = new QuotaClock { Now = new DateTimeOffset(2032, 1, 1, 23, 59, 0, TimeSpan.Zero) };
        var guard = new SendSafeguards(db, limits, clock);
        Assert.True(await guard.TryConsumeQuotaAsync(first, message, "sms", 1, default));
        clock.Now = clock.Now.AddMinutes(2);

        Assert.True(await guard.TryConsumeQuotaAsync(first, message, "sms", 4, default));
        Assert.False(await guard.TryConsumeQuotaAsync(first, Guid.NewGuid(), "sms", 2, default));
        Assert.False(await guard.TryConsumeQuotaAsync(Guid.NewGuid(), Guid.NewGuid(), "sms", 2, default));

        clock.Now = clock.Now.AddMinutes(-2);
        Assert.True(await guard.TryConsumeQuotaAsync(first, Guid.NewGuid(), "sms", 5, default));
    }

    private sealed class QuotaClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow()
        {
            return Now;
        }
    }

    [PostgresFact]
    public async Task Consecutive_provider_failures_block_the_channel_and_an_answer_unblocks_it()
    {
        var settings = new[]
        {
            ("Communications:Limits:ProviderFailuresBeforeBlocking", "3"),
            ("Communications:Limits:ProviderBlockMinutes", "10"),
        };
        var guard = Safeguards(settings);
        await guard.RecordOutcomeAsync("email", DeliveryOutcome.Unknown, default);
        await guard.RecordOutcomeAsync("email", DeliveryOutcome.NotAttempted, default);
        Assert.Null(await guard.BlockedUntilAsync("email", default));

        // A refusal is an answer: the provider works, the count starts again.
        await guard.RecordOutcomeAsync("email", DeliveryOutcome.Rejected, default);
        await Task.WhenAll(
            Enumerable
                .Range(0, 3)
                .Select(_ =>
                    Safeguards(settings).RecordOutcomeAsync("email", DeliveryOutcome.Unknown, default)
                )
        );
        var blocked = await guard.BlockedUntilAsync("email", default);
        Assert.NotNull(blocked);
        Assert.InRange(
            blocked.Value - DateTimeOffset.UtcNow,
            TimeSpan.FromMinutes(9),
            TimeSpan.FromMinutes(10)
        );
        // Channels are independent.
        Assert.Null(await guard.BlockedUntilAsync("sms", default));

        await guard.RecordOutcomeAsync("email", DeliveryOutcome.Accepted, default);
        Assert.Null(await guard.BlockedUntilAsync("email", default));
    }
}
