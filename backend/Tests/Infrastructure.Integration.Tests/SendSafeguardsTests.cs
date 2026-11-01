using GabineteFlow.Communications;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

// Allowed recipients, daily limits and the provider circuit breaker on PostgreSQL, as concurrent instances use them.
public sealed class SendSafeguardsTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private NpgsqlDataSource? source;

    private SendSafeguards Safeguards(params (string Key, string Value)[] settings) =>
        new(
            // The recipient rules never touch the database; without a test server they still run.
            source ??= NpgsqlDataSource.Create(fixture.Connection is { Length: > 0 } c ? c : "Host=unused"),
            new ConfigurationBuilder()
                .AddInMemoryCollection(
                    settings.Select(x => new KeyValuePair<string, string?>(x.Key, x.Value))
                )
                .Build(),
            TimeProvider.System
        );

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
