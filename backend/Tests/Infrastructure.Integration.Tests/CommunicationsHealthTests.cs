using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class SmsBalanceReaderTests
{
    private sealed class Handler(string body) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(
                new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body) }
            );
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            return new HttpClient(handler, false);
        }
    }

    private static UsenditSmsGateway Gateway(Handler handler, bool configured = true)
    {
        return new UsenditSmsGateway(
            new Factory(handler),
            new ConfigurationBuilder()
                .AddInMemoryCollection(
                    configured
                        ? new Dictionary<string, string?>
                        {
                            ["USendit:Username"] = "conta",
                            ["USendit:Password"] = "segredo",
                        }
                        : []
                )
                .Build(),
            NullLogger<UsenditSmsGateway>.Instance
        );
    }

    private const string Ok =
        "<AuthenticateResult><AuthenticateResultStatus>SUCCESS</AuthenticateResultStatus><UserCredits>42</UserCredits></AuthenticateResult>";

    [Fact]
    public async Task Reads_the_credits_without_sending_anything()
    {
        var handler = new Handler(Ok);

        var (credits, error) = await Gateway(handler).ReadBalanceAsync(default);

        Assert.Equal(42, credits);
        Assert.Null(error);
        Assert.EndsWith("/AuthenticateUser", Assert.Single(handler.Paths));
    }

    [Theory]
    [InlineData(
        "<r><AuthenticateResultStatus>USER_UNKNOWN</AuthenticateResultStatus></r>",
        "usendit_authentication_refused"
    )]
    [InlineData(
        "<r><AuthenticateResultStatus>SUCCESS</AuthenticateResultStatus><UserCredits>-1</UserCredits></r>",
        "usendit_invalid_balance"
    )]
    [InlineData(
        "<r><AuthenticateResultStatus>SUCCESS</AuthenticateResultStatus></r>",
        "usendit_invalid_balance"
    )]
    [InlineData("isto não é xml", "usendit_invalid_response")]
    public async Task An_unclear_answer_is_never_taken_for_a_balance(string body, string expected)
    {
        var (credits, error) = await Gateway(new Handler(body)).ReadBalanceAsync(default);

        Assert.Null(credits);
        Assert.Equal(expected, error);
    }

    [Fact]
    public async Task Without_credentials_nothing_is_called()
    {
        var handler = new Handler(Ok);

        var (credits, error) = await Gateway(handler, false).ReadBalanceAsync(default);

        Assert.Null(credits);
        Assert.Equal("usendit_not_configured", error);
        Assert.Empty(handler.Paths);
    }
}

public sealed class SmsBalanceReadingTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 2, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_failed_reading_keeps_the_last_known_balance_and_its_date()
    {
        var reading = new SmsBalanceReading(Guid.NewGuid());
        reading.Record(50, Now);

        reading.RecordFailure("usendit_unavailable", Now.AddHours(1));

        Assert.Equal(50, reading.Credits);
        Assert.Equal(Now, reading.ReadAt);
        Assert.Equal(Now.AddHours(1), reading.CheckedAt);
        Assert.Equal("usendit_unavailable", reading.LastError);
    }
}

public sealed class CommunicationsHealthPostgresTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>
{
    private sealed class ClosedGate : IDeliveryGate
    {
        public bool SendingEnabled => false;
    }

    private sealed class Database(ApplicationDbContext context) : ICommunicationsDatabase
    {
        public DbContext Context => context;
    }

    [PostgresFact]
    public async Task GetHealth_groups_and_orders_recent_failures_on_PostgreSQL()
    {
        await using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(fixture.Connection).Options
        );
        await db.Database.MigrateAsync();

        var clinicId = Guid.NewGuid();
        var orgId = Guid.NewGuid();
        db.Clinics.Add(new Clinic(clinicId, "Clínica Saúde"));
        db.Set<ClinicOrganization>().Add(new ClinicOrganization(clinicId, orgId));

        var first = OutboxMessage.Create(
            clinicId,
            orgId,
            "sms",
            "+351910000001",
            "Utente A",
            null,
            "Lembrete",
            "health-test-1-" + clinicId
        );
        first.MarkRejected("provider_timeout");

        var second = OutboxMessage.Create(
            clinicId,
            orgId,
            "sms",
            "+351910000002",
            "Utente B",
            null,
            "Lembrete",
            "health-test-2-" + clinicId
        );
        second.MarkRejected("provider_timeout");

        var third = OutboxMessage.Create(
            clinicId,
            orgId,
            "sms",
            "+351910000003",
            "Utente C",
            null,
            "Lembrete",
            "health-test-3-" + clinicId
        );
        third.MarkRejected("invalid_number");

        var now = DateTimeOffset.UtcNow;
        var future = Retry("future", AppointmentNotificationPlanner.Reminder, now);
        var overdueRetry = Retry("overdue", AppointmentNotificationPlanner.Reminder, now.AddHours(-1));
        var bounded = Retry("bounded", AppointmentNotificationPlanner.Confirmation, now);
        db.Set<OutboxMessage>().AddRange(first, second, third, future, overdueRetry, bounded);
        await db.SaveChangesAsync();

        var service = new CommunicationsService(new Database(db), new ClosedGate());
        var health = await service.GetHealthAsync(clinicId, default);

        Assert.Equal(3, health.FailedLast24Hours);
        Assert.Equal(2, health.OverdueMessages);
        Assert.Equal(2, health.RecentFailures.Count);
        Assert.Equal(new CommunicationFailureCount("provider_timeout", 2), health.RecentFailures[0]);
        Assert.Equal(new CommunicationFailureCount("invalid_number", 1), health.RecentFailures[1]);

        OutboxMessage Retry(string key, string type, DateTimeOffset attemptedAt)
        {
            var message = OutboxMessage.Create(
                clinicId,
                orgId,
                "sms",
                "+351910000004",
                null,
                null,
                "Teste",
                key,
                type
            );
            message.MarkFailed("Fornecedor indisponível", attemptedAt);
            return message;
        }
    }

    private sealed class ThrowingSmsAccountSource : ISmsAccountSource
    {
        public Task<IReadOnlyDictionary<string, string?>?> LoadAsync(
            Guid organizationId,
            CancellationToken ct
        )
        {
            throw new InvalidOperationException("Chave de cifra indisponível");
        }
    }

    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unreadable_sms_account_blocks_platform_credentials_and_explains_the_health_warning(
        bool storedAccounts
    )
    {
        await using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(fixture.Connection).Options
        );
        await db.Database.MigrateAsync();

        var clinicId = Guid.NewGuid();
        var orgId = Guid.NewGuid();
        db.Clinics.Add(new Clinic(clinicId, "Clínica Sem SMS"));
        db.Set<ClinicOrganization>().Add(new ClinicOrganization(clinicId, orgId));
        await db.SaveChangesAsync();

        var baseline = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Communications:Delivery:Mode"] = "Live",
                    ["USendit:Username"] = "platform-user",
                    ["USendit:Password"] = "platform-pass",
                    ["USendit:Sender"] = "Platform",
                    ["USendit:Endpoint"] = DeliveryConfiguration.UsenditProductionEndpoint,
                    ["USendit:CreditsPerSegmentPortugal"] = "1",
                    ["USendit:CreditsPerSegmentInternational"] = "4",
                    ["Communications:RecipientHashKey"] = "test-only-stable-hmac-key-at-least-32-characters",
                    ["Communications:Limits:SmsCreditsPerOrganizationPerDay"] = "100",
                    ["Communications:Limits:SmsCreditsPlatformPerDay"] = "100",
                    ["Communications:RestrictRecipients"] = "false",
                }
            )
            .Build();
        Assert.True(new DeliveryConfiguration(baseline).Sms.Ready);
        var smsConfig = new SmsAccountConfiguration(baseline, storedAccounts);
        var delivery = new DeliveryConfiguration(smsConfig);
        var service = new CommunicationsService(
            new Database(db),
            delivery,
            delivery: delivery,
            accountConfiguration: smsConfig,
            accountSource: new ThrowingSmsAccountSource()
        );

        var summary = await service.GetSummaryAsync(clinicId, default);
        var health = await service.GetHealthAsync(clinicId, default);

        Assert.False(summary.SendingEnabled);
        Assert.NotNull(summary.Channels);
        var smsStatus = Assert.Single(summary.Channels, c => c.Channel == "sms");
        Assert.False(smsStatus.Ready);
        Assert.False(health.SendingEnabled);
        Assert.Contains("Conta SMS guardada ilegível.", health.Warnings);
    }
}
