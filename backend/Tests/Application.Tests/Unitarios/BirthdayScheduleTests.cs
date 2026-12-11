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
        var pageContext = new BirthdayDispatcher.BirthdayPageContext([], [], null, [], [], [], [], []);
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

    [Fact]
    public void Window_handles_midnight_dst_transitions_without_throwing()
    {
        // Cuba (America/Havana) springs forward at 00:00 -> 01:00 on the second Sunday of March (2031-03-09).
        var springForwardEve = BirthdaySchedule.Window(
            new DateTimeOffset(2031, 3, 8, 15, 0, 0, TimeSpan.Zero),
            "America/Havana"
        );
        Assert.Equal(new DateOnly(2031, 3, 8), springForwardEve.Day);
        Assert.Equal(new DateTimeOffset(2031, 3, 8, 17, 0, 0, TimeSpan.Zero), springForwardEve.Noon);
        Assert.Equal(new DateTimeOffset(2031, 3, 9, 5, 0, 0, TimeSpan.Zero), springForwardEve.End);

        // Cuba falls back at 01:00 -> 00:00 on the first Sunday of November (2031-11-02); midnight is ambiguous.
        var fallBackEve = BirthdaySchedule.Window(
            new DateTimeOffset(2031, 11, 1, 15, 0, 0, TimeSpan.Zero),
            "America/Havana"
        );
        Assert.Equal(new DateOnly(2031, 11, 1), fallBackEve.Day);
        Assert.Equal(new DateTimeOffset(2031, 11, 1, 16, 0, 0, TimeSpan.Zero), fallBackEve.Noon);
        Assert.Equal(new DateTimeOffset(2031, 11, 2, 4, 0, 0, TimeSpan.Zero), fallBackEve.End);
    }

    [Fact]
    public void OrderAuthoritativeLinks_picks_most_recently_verified_link_deterministically_when_multiple_exist()
    {
        var clinicId = Guid.NewGuid();
        var patientId = Guid.NewGuid();
        var oldConnection = Guid.NewGuid();
        var newConnection = Guid.NewGuid();
        var older = new GabineteFlow.Domain.Entities.ExternalCustomerReference(
            clinicId,
            patientId,
            oldConnection,
            101,
            "OLD-101",
            new DateTimeOffset(2030, 1, 1, 10, 0, 0, TimeSpan.Zero)
        );
        var newer = new GabineteFlow.Domain.Entities.ExternalCustomerReference(
            clinicId,
            patientId,
            newConnection,
            202,
            "NEW-202",
            new DateTimeOffset(2031, 1, 1, 10, 0, 0, TimeSpan.Zero)
        );
        var links = new[] { older, newer }.AsQueryable();

        var chosen = OutboxProcessor
            .OrderAuthoritativeLinks(links, clinicId, patientId, birthdayConnectionId: null)
            .FirstOrDefault();
        Assert.NotNull(chosen);
        Assert.Equal(newConnection, chosen!.ConnectionId);
        Assert.Equal("NEW-202", chosen.CustomerKey);

        var explicitOld = OutboxProcessor
            .OrderAuthoritativeLinks(links, clinicId, patientId, birthdayConnectionId: oldConnection)
            .FirstOrDefault();
        Assert.NotNull(explicitOld);
        Assert.Equal(oldConnection, explicitOld!.ConnectionId);
    }

    [Fact]
    public void LocalToUtc_accepts_local_kind_without_throwing_for_non_local_timezone()
    {
        var nonLocalZone = TimeZoneInfo.CreateCustomTimeZone(
            "TestOffsetZone",
            TimeSpan.FromHours(5),
            "TestOffsetZone",
            "TestOffsetZone"
        );
        var localKind = new DateTime(2031, 6, 15, 12, 0, 0, DateTimeKind.Local);

        var utc = OutboxProcessor.LocalToUtc(localKind, nonLocalZone);

        Assert.Equal(new DateTimeOffset(2031, 6, 15, 7, 0, 0, TimeSpan.Zero), utc);
    }

    [Fact]
    public void LocalToUtc_rejects_an_instant_already_in_utc()
    {
        var utc = new DateTime(2031, 6, 15, 12, 0, 0, DateTimeKind.Utc);

        Assert.Throws<ArgumentException>(() =>
            OutboxProcessor.LocalToUtc(utc, TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon"))
        );
    }
}
