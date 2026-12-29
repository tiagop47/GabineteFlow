using System.Globalization;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Scheduling.Abstractions;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class OnlineBookingSlotHelperTests
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return now;
        }
    }

    [Theory]
    [InlineData("2026-01-05T10:15:00.0000000+00:00", "2026-01-05T10:15:00.0000000+00:00")]
    [InlineData("2026-01-05T10:15:00.0000001+00:00", "2026-01-05T10:30:00+00:00")]
    [InlineData("2026-01-05T10:15:30+00:00", "2026-01-05T10:30:00+00:00")]
    [InlineData("2026-01-05T10:59:59+00:00", "2026-01-05T11:00:00+00:00")]
    [InlineData("2026-01-05T23:59:59+00:00", "2026-01-06T00:00:00+00:00")]
    [InlineData("2026-01-05T10:14:00+00:00", "2026-01-05T10:15:00+00:00")]
    [InlineData("2026-01-05T10:15:30+01:00", "2026-01-05T10:30:00+01:00")]
    [InlineData("2026-01-05T10:15:30-01:00", "2026-01-05T10:30:00-01:00")]
    public void Align_rounds_up_to_the_next_step_without_dropping_sub_minute_time(
        string input,
        string expected
    )
    {
        var value = DateTimeOffset.Parse(input, CultureInfo.InvariantCulture);
        var result = OnlineBookingSlotHelper.Align(value, 15);
        Assert.Equal(DateTimeOffset.Parse(expected, CultureInfo.InvariantCulture), result);
        Assert.Equal(value.Offset, result.Offset);
    }

    // 2030-05-02 in UTC: with zero notice the window opens at 23:59:30 and ceiling alignment
    // pushes the first candidate to next-day 00:00, exactly the day end. No slot search may run.
    private static readonly DateTimeOffset CollapsedWindowNow = new(2030, 5, 2, 23, 59, 30, TimeSpan.Zero);

    private static OnlineBookingSettings EnabledSettings(Guid clinicId, params Guid[] serviceIds)
    {
        var settings = new OnlineBookingSettings(clinicId, "clinica");
        settings.Update(true, "clinica", 0, 30, serviceIds, null, null);
        return settings;
    }

    [Fact]
    public async Task GetSlotsAsync_returns_empty_without_searching_when_alignment_reaches_the_window_end()
    {
        var clinicId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var practitionerId = Guid.NewGuid();

        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        booking
            .Setup(x => x.GetSettingsAsync(clinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(EnabledSettings(clinicId, serviceId));
        booking
            .Setup(x => x.GetClinicAsync(clinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(("Clínica", "UTC"));
        booking
            .Setup(x => x.ListBookablePractitionersAsync(clinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PublicPractitioner(practitionerId, "Ana")]);
        booking
            .Setup(x =>
                x.ListServicesAsync(
                    clinicId,
                    It.Is<IReadOnlyList<Guid>>(ids => ids.Contains(serviceId)),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([new PublicService(serviceId, "Consulta", 30)]);
        var slots = new Mock<ISlotRepository>(MockBehavior.Strict);

        var sut = new OnlineBookingPublicCatalogService(
            booking.Object,
            booking.Object,
            Mock.Of<IAppointmentApplication>(),
            slots.Object,
            new FixedClock(CollapsedWindowNow)
        );

        var result = await sut.GetSlotsAsync(
            new PublicBookingTarget(clinicId, Guid.NewGuid()),
            serviceId,
            null,
            "2030-05-02",
            CancellationToken.None
        );

        Assert.Empty(result);
        slots.Verify(
            x =>
                x.SearchManyAsync(
                    It.IsAny<Guid>(),
                    It.IsAny<IReadOnlyList<Guid>>(),
                    It.IsAny<Guid>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task GetProposalSlotsAsync_returns_empty_without_searching_when_alignment_reaches_the_window_end()
    {
        var clinicId = Guid.NewGuid();
        var appointmentId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var practitionerId = Guid.NewGuid();
        var equipmentId = Guid.NewGuid();

        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        booking
            .Setup(x => x.GetProposalSlotTargetAsync(clinicId, appointmentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new OnlineRequestSlotTarget(
                    serviceId,
                    practitionerId,
                    equipmentId,
                    true,
                    AppointmentStatus.Scheduled,
                    "Online",
                    true,
                    true,
                    false,
                    CollapsedWindowNow.AddHours(1)
                )
            );
        booking
            .Setup(x => x.GetSettingsAsync(clinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(EnabledSettings(clinicId, serviceId));
        booking
            .Setup(x => x.GetClinicAsync(clinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(("Clínica", "UTC"));
        booking
            .Setup(x => x.ListBookablePractitionersAsync(clinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PublicPractitioner(practitionerId, "Ana")]);
        booking
            .Setup(x =>
                x.ListServicesAsync(
                    clinicId,
                    It.Is<IReadOnlyList<Guid>>(ids => ids.Contains(serviceId)),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([new PublicService(serviceId, "Consulta", 30, equipmentId)]);
        var slots = new Mock<ISlotRepository>(MockBehavior.Strict);

        var sut = new OnlineBookingRequestsService(
            booking.Object,
            booking.Object,
            booking.Object,
            Mock.Of<IAppointmentApplication>(),
            slots.Object,
            new FixedClock(CollapsedWindowNow)
        );

        var result = await sut.GetProposalSlotsAsync(
            clinicId,
            appointmentId,
            "2030-05-02",
            CancellationToken.None
        );

        Assert.Empty(result);
        slots.Verify(
            x =>
                x.SearchManyAsync(
                    It.IsAny<Guid>(),
                    It.IsAny<IReadOnlyList<Guid>>(),
                    It.IsAny<Guid>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }
}
