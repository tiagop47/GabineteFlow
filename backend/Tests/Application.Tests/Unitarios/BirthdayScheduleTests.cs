using GabineteFlow.Communications;
using GabineteFlow.Infrastructure;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class BirthdayScheduleTests
{
    [Fact]
    public void A_future_local_birth_date_is_rejected_and_anonymization_clears_the_date()
    {
        var now = new DateTimeOffset(2031, 2, 28, 0, 0, 0, TimeSpan.Zero);
        Assert.Throws<GabineteFlow.Domain.Exceptions.DomainException>(() =>
            new GabineteFlow.Domain.Entities.Patient(Guid.NewGuid(), "Teste", now, birthDate: new(2031, 3, 1))
        );
        var patient = new GabineteFlow.Domain.Entities.Patient(
            Guid.NewGuid(),
            "Teste",
            now,
            birthDate: new(2000, 2, 29)
        );
        patient.Anonymize("Paciente anonimizado");
        Assert.Null(patient.BirthDate);
        Assert.Throws<GabineteFlow.Domain.Exceptions.DomainException>(() =>
            patient.ChangeBirthDate(new(2000, 2, 29), new(2031, 2, 28))
        );
    }

    [Fact]
    public void Update_json_distinguishes_an_omitted_date_from_an_explicit_clear()
    {
        var options = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var omitted =
            System.Text.Json.JsonSerializer.Deserialize<GabineteFlow.Application.Dtos.UpdatePatient>(
                """{"name":"Teste","version":1}""",
                options
            )!;
        var cleared =
            System.Text.Json.JsonSerializer.Deserialize<GabineteFlow.Application.Dtos.UpdatePatient>(
                """{"name":"Teste","version":1,"birthDate":null}""",
                options
            )!;
        Assert.False(omitted.BirthDateSpecified);
        Assert.True(cleared.BirthDateSpecified);
        Assert.Null(cleared.BirthDate);
    }

    [Theory]
    [InlineData("2000-02-29", "2031-02-28", true)]
    [InlineData("2000-02-29", "2032-02-28", false)]
    [InlineData("2000-02-29", "2032-02-29", true)]
    [InlineData("2000-02-29", "2031-03-01", false)]
    [InlineData("2000-11-01", "2031-11-01", true)]
    [InlineData("2040-11-01", "2031-11-01", false)]
    public void Birthday_follows_the_approved_leap_day_rule(string birth, string today, bool expected) =>
        Assert.Equal(expected, BirthdaySchedule.Matches(DateOnly.Parse(birth), DateOnly.Parse(today)));

    [Theory]
    [InlineData("2031-06-01T02:00:00Z", "Europe/Lisbon", "2031-06-01T11:00:00Z", "2031-06-01T23:00:00Z")]
    [InlineData("2031-02-28T02:00:00Z", "Europe/Lisbon", "2031-02-28T12:00:00Z", "2031-03-01T00:00:00Z")]
    [InlineData("2031-06-01T02:00:00Z", "America/New_York", "2031-05-31T16:00:00Z", "2031-06-01T04:00:00Z")]
    public void Noon_and_expiry_use_the_clinic_day_and_time_zone(
        string now,
        string zone,
        string noon,
        string end
    )
    {
        var window = BirthdaySchedule.Window(DateTimeOffset.Parse(now), zone);
        Assert.Equal(DateTimeOffset.Parse(noon), window.Noon);
        Assert.Equal(DateTimeOffset.Parse(end), window.End);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("0000-00-00", null)]
    [InlineData("2000-02-30", null)]
    [InlineData("2040-01-01", null)]
    [InlineData("2000-02-29", "2000-02-29")]
    [InlineData("2000-02-29 00:00:00", "2000-02-29")]
    public void Xd_dates_reject_zero_invalid_empty_and_future_values(string? value, string? expected) =>
        Assert.Equal(
            expected is null ? (DateOnly?)null : DateOnly.Parse(expected),
            XdReadAdapter.ParseBirthDate(value, new(2031, 2, 28))
        );

    [Fact]
    public void EvaluatePatientBirthday_rejects_anonymized_patient_even_when_active_is_true()
    {
        var now = new DateTimeOffset(2031, 2, 28, 13, 0, 0, TimeSpan.Zero);
        var clinicContext = new BirthdayDispatcher.ClinicPlanContext(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Gabinete Teste",
            BirthdaySchedule.Window(now, "Europe/Lisbon"),
            now
        );
        var pageContext = new BirthdayDispatcher.BirthdayPageContext([], [], null, [], [], [], []);
        var anonymizedButActive = new BirthdayDispatcher.BirthdayRecipient(
            Guid.NewGuid(),
            "Paciente Anonimizado",
            "+351912000492",
            Active: true,
            IsAnonymized: true,
            BirthDate: new(2000, 2, 29)
        );

        var (candidate, skipReason) = BirthdayDispatcher.EvaluatePatientBirthday(
            clinicContext,
            pageContext,
            anonymizedButActive
        );

        Assert.Null(candidate);
        Assert.Equal("Inativos", skipReason);
    }
}
