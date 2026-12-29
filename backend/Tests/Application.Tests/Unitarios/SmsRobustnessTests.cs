using GabineteFlow.Communications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace GabineteFlow.Application.Tests.Unitarios;

/// <summary>Cost, timing and provider answers that must never lose or double a mandatory SMS.</summary>
public sealed class SmsRobustnessTests
{
    [Theory]
    [InlineData(AppointmentNotificationPlanner.Reminder)]
    [InlineData(BirthdaySchedule.MessageType)]
    public void Mandatory_sms_retry_outlives_the_old_limit_but_other_failures_remain_bounded(
        string messageType
    )
    {
        var message = RetryMessage(messageType);
        var now = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
        var deadline = now.AddHours(8);

        foreach (var delay in new[] { 1, 4, 16, 64, 64, 64 })
        {
            message.MarkProcessing();
            OutboxProcessor.MarkNotAttempted(
                message,
                "Temporariamente indisponível",
                now,
                deadline,
                "Europe/Lisbon"
            );
            Assert.Equal(OutboxMessageStatus.Pending, message.Status);
            Assert.Equal(now.AddMinutes(delay), message.NextAttemptAt);
            now = message.NextAttemptAt;
        }

        for (var failure = 1; failure < 5; failure++)
        {
            message.MarkProcessing();
            message.MarkFailed("Erro interno antes do envio", now);
            Assert.Equal(OutboxMessageStatus.Pending, message.Status);
            Assert.Equal(now.AddMinutes(64), message.NextAttemptAt);
            now = message.NextAttemptAt;
        }

        message.MarkProcessing();
        message.MarkFailed("Evento já reservado", now);
        Assert.Equal(OutboxMessageStatus.Failed, message.Status);
        Assert.Equal(11, message.AttemptCount);
    }

    [Theory]
    [InlineData("2026-03-28T20:59:00Z", "Europe/Lisbon", "2026-03-29T07:00:00Z", true)]
    [InlineData("2026-10-24T20:00:00Z", "Europe/Lisbon", "2026-10-25T08:00:00Z", true)]
    [InlineData("2026-01-15T21:59:00Z", "Atlantic/Azores", "2026-01-16T09:00:00Z", true)]
    [InlineData("2026-03-28T20:59:00Z", "Europe/Lisbon", "2026-03-29T07:00:00Z", false)]
    public void Mandatory_retry_uses_the_next_local_window_only_if_it_precedes_the_deadline(
        string start,
        string zone,
        string opening,
        bool useful
    )
    {
        var message = RetryMessage(AppointmentNotificationPlanner.Reminder);
        message.MarkProcessing();
        var next = DateTimeOffset.Parse(opening);
        OutboxProcessor.MarkNotAttempted(
            message,
            "Temporariamente indisponível",
            DateTimeOffset.Parse(start),
            useful ? next.AddMinutes(1) : next,
            zone
        );
        Assert.Equal(useful ? OutboxMessageStatus.Pending : OutboxMessageStatus.Failed, message.Status);
        if (useful)
        {
            Assert.Equal(next, message.NextAttemptAt);
        }
        else
        {
            Assert.Contains("contacte o paciente", message.LastError);
        }
    }

    private static OutboxMessage RetryMessage(string type)
    {
        return OutboxMessage.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "sms",
            "+351900000000",
            null,
            null,
            "Teste",
            "key",
            type
        );
    }

    [Fact]
    public async Task An_exception_during_the_provider_exchange_is_not_proof_of_no_send()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["USendit:Username"] = "fixture",
                    ["USendit:Password"] = "fixture",
                }
            )
            .Build();
        var gateway = new UsenditSmsGateway(
            new InterruptedExchange(),
            config,
            NullLogger<UsenditSmsGateway>.Instance
        );
        var result = await gateway.SendAsync(
            new SmsSubmission(Guid.NewGuid(), "+351900000000", "Teste", "Gabinete"),
            default
        );
        Assert.Equal(DeliveryOutcome.Unknown, result.Outcome);
    }

    private sealed class InterruptedExchange : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            return new HttpClient(this, false);
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            throw new InvalidOperationException("Falha sintética depois de iniciar o pedido.");
        }
    }

    [Theory]
    [InlineData("Maria da Conceição Simões", "Maria da Conceicao Simoes")]
    [InlineData("João Gonçalves Magalhães", "Joao Goncalves Magalhaes")]
    [InlineData("Antónia Pêra Ângela Úrsula", "Antonia Pera Angela Ursula")]
    [InlineData("José André", "José André")] // é is GSM-7: kept
    [InlineData("Clínica d’Ávila – Saúde", "Clinica d'Avila - Saude")]
    public void Inserted_data_keeps_the_sms_in_gsm7(string value, string expected)
    {
        var converted = SmsSegmentEstimator.ToGsm(value);
        Assert.Equal(expected, converted);
        Assert.Equal(SmsEncoding.Gsm7, SmsSegmentEstimator.Estimate(converted).Encoding);
    }

    [Fact]
    public void An_emoji_is_kept_so_the_estimate_still_refuses_it()
    {
        Assert.Throws<Domain.Exceptions.DomainException>(() =>
            SmsSegmentEstimator.Estimate(SmsSegmentEstimator.ToGsm("Ana 🎂"))
        );
    }

    [Fact]
    public void A_long_accented_name_fits_one_birthday_segment()
    {
        var content = BirthdaySchedule.Content("Maria da Conceição Simões Magalhães", "Clínica São João");
        Assert.Equal(
            "Parabens, Maria! A equipa de Clinica Sao Joao deseja-lhe um feliz aniversario.",
            content
        );
        var estimate = SmsSegmentEstimator.Estimate(content);
        Assert.Equal(SmsEncoding.Gsm7, estimate.Encoding);
        Assert.Equal(1, estimate.Segments);
    }

    [Theory]
    [InlineData("912345678", "+351912345678")]
    [InlineData("351912345678", "+351912345678")]
    [InlineData("+351 912 345 678", "+351912345678")]
    [InlineData("00351912345678", "+351912345678")]
    [InlineData("351212345678", null)] // landline with country code: not guessed
    [InlineData("212345678", null)]
    [InlineData("912345678 / 934567890", null)] // which one is the patient's is not guessed
    public void Portuguese_mobiles_are_recognised_without_guessing(string phone, string? expected)
    {
        Assert.Equal(expected, AppointmentNotificationPlanner.InternationalPhone(phone));
    }

    [Theory]
    [InlineData(429, "NotAttempted")]
    [InlineData(401, "NotAttempted")]
    [InlineData(403, "NotAttempted")]
    [InlineData(408, "Unknown")]
    [InlineData(400, "Rejected")]
    [InlineData(404, "Rejected")]
    [InlineData(500, "Unknown")]
    [InlineData(503, "Unknown")]
    public void Http_errors_never_lose_a_retryable_sms_nor_repeat_a_possible_one(int status, string expected)
    {
        Assert.Equal(Enum.Parse<DeliveryOutcome>(expected), UsenditSmsGateway.HttpOutcome(status));
    }

    [Theory]
    // Winter: midnight UTC is midnight in Lisbon, so it waits for 08:00 (08:00 UTC).
    [InlineData("2026-01-15T18:00:00Z", "Europe/Lisbon", "2026-01-16T08:00:00Z")]
    // Summer: midnight UTC is 01:00 in Lisbon; 08:00 local is 07:00 UTC.
    [InlineData("2026-07-15T18:00:00Z", "Europe/Lisbon", "2026-07-16T07:00:00Z")]
    // The Azores (UTC-1 in winter): midnight UTC is 23:00 of the same day locally, so 08:00 of the next day.
    [InlineData("2026-01-15T18:00:00Z", "Atlantic/Azores", "2026-01-16T09:00:00Z")]
    [InlineData("2026-01-15T18:00:00Z", "Invalid/Zone", "2026-01-16T08:00:00Z")]
    public void A_daily_limit_never_sends_in_the_middle_of_the_night(string now, string zone, string expected)
    {
        Assert.Equal(
            DateTimeOffset.Parse(expected),
            OutboxProcessor.AfterDailyLimit(DateTimeOffset.Parse(now), zone)
        );
    }
}
