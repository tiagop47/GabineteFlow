using GabineteFlow.Communications;

namespace GabineteFlow.Application.Tests.Unitarios;

/// <summary>Cost, timing and provider answers that must never lose or double a mandatory SMS.</summary>
public sealed class SmsRobustnessTests
{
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
        Assert.Throws<GabineteFlow.Domain.Exceptions.DomainException>(() =>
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
    public void Portuguese_mobiles_are_recognised_without_guessing(string phone, string? expected) =>
        Assert.Equal(expected, AppointmentNotificationPlanner.InternationalPhone(phone));

    [Theory]
    [InlineData(429, "NotAttempted")]
    [InlineData(401, "NotAttempted")]
    [InlineData(403, "NotAttempted")]
    [InlineData(408, "Unknown")]
    [InlineData(400, "Rejected")]
    [InlineData(404, "Rejected")]
    [InlineData(500, "Unknown")]
    [InlineData(503, "Unknown")]
    public void Http_errors_never_lose_a_retryable_sms_nor_repeat_a_possible_one(
        int status,
        string expected
    ) => Assert.Equal(Enum.Parse<DeliveryOutcome>(expected), UsenditSmsGateway.HttpOutcome(status));

    [Theory]
    // Winter: midnight UTC is midnight in Lisbon, so it waits for 08:00 (08:00 UTC).
    [InlineData("2026-01-15T18:00:00Z", "Europe/Lisbon", "2026-01-16T08:00:00Z")]
    // Summer: midnight UTC is 01:00 in Lisbon; 08:00 local is 07:00 UTC.
    [InlineData("2026-07-15T18:00:00Z", "Europe/Lisbon", "2026-07-16T07:00:00Z")]
    // The Azores (UTC-1 in winter): midnight UTC is 23:00 of the same day locally, so 08:00 of the next day.
    [InlineData("2026-01-15T18:00:00Z", "Atlantic/Azores", "2026-01-16T09:00:00Z")]
    [InlineData("2026-01-15T18:00:00Z", "Invalid/Zone", "2026-01-16T08:00:00Z")]
    public void A_daily_limit_never_sends_in_the_middle_of_the_night(
        string now,
        string zone,
        string expected
    ) =>
        Assert.Equal(
            DateTimeOffset.Parse(expected),
            OutboxProcessor.AfterDailyLimit(DateTimeOffset.Parse(now), zone)
        );
}
