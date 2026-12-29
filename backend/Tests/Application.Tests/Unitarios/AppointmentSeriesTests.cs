using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Services;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class AppointmentSeriesTests
{
    private const string Start = "2030-01-07T10:00:00Z";
    private readonly ClinicContext context = new(Guid.NewGuid(), "reception");
    private readonly AppointmentApplication application = new(
        new Mock<IAppointmentRepository>(MockBehavior.Strict).Object,
        TimeProvider.System
    );
    private readonly ScheduleAppointmentSeriesRequest valid = new(
        Guid.NewGuid(),
        Guid.NewGuid(),
        Guid.NewGuid(),
        [Start]
    );

    [Fact]
    public async Task Preview_and_commit_require_one_to_twenty_four_explicit_instants()
    {
        IReadOnlyList<string>[] invalid =
        [
            null!,
            [],
            Enumerable.Repeat(Start, 25).ToArray(),
            [Start, "2030-01-14T10:00:00"],
            [Start, "invalid"],
            [Start, null!],
        ];
        foreach (var starts in invalid)
        {
            var preview = new PreviewAppointmentSeriesRequest(
                valid.PatientId,
                valid.ServiceId,
                valid.PractitionerId,
                starts
            );
            await Assert.ThrowsAsync<DomainException>(() =>
                application.PreviewSeriesAsync(context, preview, default)
            );
            await Assert.ThrowsAsync<DomainException>(() =>
                application.ScheduleSeriesAsync(context, valid with { StartsAt = starts }, "series", default)
            );
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(89)]
    public async Task Commit_requires_a_key_with_room_for_slot_suffixes(int length)
    {
        await Assert.ThrowsAsync<DomainException>(() =>
            application.ScheduleSeriesAsync(context, valid, new string('a', length), default)
        );
    }

    [Fact]
    public async Task Commit_validates_participants_duration_price_and_notes_before_persistence()
    {
        ScheduleAppointmentSeriesRequest[] invalid =
        [
            valid with
            {
                PatientId = Guid.Empty,
            },
            valid with
            {
                ServiceId = Guid.Empty,
            },
            valid with
            {
                PractitionerId = Guid.Empty,
            },
            valid with
            {
                DurationMinutes = 4,
            },
            valid with
            {
                ExpectedPrice = -1m,
            },
            valid with
            {
                AdministrativeNotes = new string('x', 1001),
            },
        ];
        foreach (var request in invalid)
        {
            await Assert.ThrowsAsync<DomainException>(() =>
                application.ScheduleSeriesAsync(context, request, "series", default)
            );
        }
    }

    [Fact]
    public void PrepareSeries_normalizes_blank_notes_and_caps_the_key_at_88_characters()
    {
        var key = new string('k', 88);
        var (blank, blankKey, blankHash) = AppointmentApplication.PrepareSeries(
            valid with
            {
                AdministrativeNotes = "   ",
            },
            key
        );
        var (none, _, noneHash) = AppointmentApplication.PrepareSeries(valid, key);
        Assert.Equal(key, blankKey);
        Assert.Null(blank.AdministrativeNotes);
        Assert.Equal(none.AdministrativeNotes, blank.AdministrativeNotes);
        Assert.Equal(noneHash, blankHash);
        Assert.Throws<DomainException>(() =>
            AppointmentApplication.PrepareSeries(valid, new string('k', 89))
        );
    }
}
