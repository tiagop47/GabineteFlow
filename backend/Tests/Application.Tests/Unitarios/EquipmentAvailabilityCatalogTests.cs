using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Scheduling.Abstractions;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class EquipmentAvailabilityCatalogTests
{
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static (
        OnlineBookingPublicCatalogService Service,
        Mock<IOnlineBookingRepository> Booking,
        Mock<ISlotRepository> Slots,
        PublicBookingTarget Target
    ) CreateSut(
        DateTimeOffset now,
        string timeZone,
        IReadOnlyList<PublicEquipmentAvailability> machines,
        IReadOnlyList<PublicService> services,
        IReadOnlyList<PublicPractitioner> practitioners
    )
    {
        var orgId = Guid.NewGuid();
        var clinicId = Guid.NewGuid();
        var settings = new OnlineBookingSettings(clinicId, "loja-teste");
        settings.Update(true, "loja-teste", 0, 30, services.Select(s => s.Id).ToArray(), null, null, false);

        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        booking
            .Setup(x => x.GetSettingsAsync(clinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        booking
            .Setup(x => x.ListPublishedEquipmentStateAsync(clinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(machines);
        booking
            .Setup(x => x.GetClinicAsync(clinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(("Loja Teste", timeZone));
        booking
            .Setup(x =>
                x.ListServicesAsync(clinicId, It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(services);
        booking
            .Setup(x => x.ListBookablePractitionersAsync(clinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(practitioners);

        var appointments = new Mock<IAppointmentApplication>(MockBehavior.Loose);
        var slots = new Mock<ISlotRepository>(MockBehavior.Strict);

        var sut = new OnlineBookingPublicCatalogService(
            booking.Object,
            appointments.Object,
            slots.Object,
            new FixedTime(now)
        );
        return (sut, booking, slots, new PublicBookingTarget(clinicId, orgId));
    }

    [Fact]
    public async Task Searches_at_most_once_per_machine_using_its_shortest_published_service()
    {
        var now = DateTimeOffset.Parse("2026-11-09T09:00:00+00:00");
        var machineA = Guid.NewGuid();
        var machineB = Guid.NewGuid();
        var machineMaint = Guid.NewGuid();
        var practitioner = Guid.NewGuid();

        var svcA45 = new PublicService(Guid.NewGuid(), "A 45m", 45, machineA);
        var svcA15 = new PublicService(Guid.NewGuid(), "A 15m", 15, machineA);
        var svcA30 = new PublicService(Guid.NewGuid(), "A 30m", 30, machineA);
        var svcB20 = new PublicService(Guid.NewGuid(), "B 20m", 20, machineB);
        var svcB40 = new PublicService(Guid.NewGuid(), "B 40m", 40, machineB);

        var machines = new[]
        {
            new PublicEquipmentAvailability(machineA, "Máquina A", null, false, null, null),
            new PublicEquipmentAvailability(machineB, "Máquina B", null, false, null, null),
            new PublicEquipmentAvailability(machineMaint, "Máquina M", null, true, null, null),
        };

        var (sut, _, slots, target) = CreateSut(
            now,
            "Europe/Lisbon",
            machines,
            [svcA45, svcA15, svcA30, svcB20, svcB40],
            [new PublicPractitioner(practitioner, "Ana")]
        );

        var searchedServices = new List<Guid>();
        slots
            .Setup(x =>
                x.SearchManyAsync(
                    target.ClinicId,
                    It.IsAny<IReadOnlyList<Guid>>(),
                    It.IsAny<Guid>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<DateTimeOffset>(),
                    OnlineBookingService.StepMinutes,
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<
                Guid,
                IReadOnlyList<Guid>,
                Guid,
                DateTimeOffset,
                DateTimeOffset,
                int,
                CancellationToken
            >((_, _, serviceId, _, _, _, _) => searchedServices.Add(serviceId))
            .ReturnsAsync(
                (
                    Guid _,
                    IReadOnlyList<Guid> pIds,
                    Guid serviceId,
                    DateTimeOffset from,
                    DateTimeOffset _,
                    int _,
                    CancellationToken _
                ) =>
                    new Dictionary<Guid, SlotSearchResult>
                    {
                        [pIds[0]] = new(
                            [new AvailableSlot(pIds[0], from.AddHours(1), from.AddHours(1).AddMinutes(15))],
                            "Europe/Lisbon",
                            false
                        ),
                    }
            );

        var result = await sut.GetEquipmentAvailabilityAsync(target, CancellationToken.None);

        Assert.Equal([svcA15.Id, svcB20.Id], searchedServices);
        Assert.Equal(3, result.Count);
        Assert.Equal(svcA15.Id, result[0].ServiceId);
        Assert.Equal(svcB20.Id, result[1].ServiceId);
        Assert.Null(result[2].NextFreeStartsAtUtc);
        Assert.Null(result[2].ServiceId);
    }

    [Fact]
    public async Task Uses_civil_seven_day_horizon_across_march_spring_forward_dst()
    {
        // Europe/Lisbon switches from WET (+00:00) to WEST (+01:00) on 2026-03-29.
        // 7 civil days from 2026-03-23 00:00 WET end at 2026-03-30 00:00 WEST = 2026-03-29T23:00:00Z (167h).
        var now = DateTimeOffset.Parse("2026-03-23T00:00:00+00:00");
        var expectedHorizonUtc = DateTimeOffset.Parse("2026-03-29T23:00:00+00:00");
        var machine = Guid.NewGuid();
        var practitioner = Guid.NewGuid();
        var svc = new PublicService(Guid.NewGuid(), "Sessão 20m", 20, machine);

        var (sut, _, slots, target) = CreateSut(
            now,
            "Europe/Lisbon",
            [new PublicEquipmentAvailability(machine, "Cabine", null, false, null, null)],
            [svc],
            [new PublicPractitioner(practitioner, "Ana")]
        );

        var ranges = new List<(DateTimeOffset From, DateTimeOffset To)>();
        slots
            .Setup(x =>
                x.SearchManyAsync(
                    target.ClinicId,
                    It.IsAny<IReadOnlyList<Guid>>(),
                    svc.Id,
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<DateTimeOffset>(),
                    OnlineBookingService.StepMinutes,
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<
                Guid,
                IReadOnlyList<Guid>,
                Guid,
                DateTimeOffset,
                DateTimeOffset,
                int,
                CancellationToken
            >((_, _, _, from, to, _, _) => ranges.Add((from, to)))
            .ReturnsAsync(
                new Dictionary<Guid, SlotSearchResult> { [practitioner] = new([], "Europe/Lisbon", false) }
            );

        await sut.GetEquipmentAvailabilityAsync(target, CancellationToken.None);

        var (from, to) = Assert.Single(ranges);
        Assert.Equal(now, from);
        Assert.Equal(expectedHorizonUtc, to);
        Assert.Equal(TimeSpan.FromHours(167), to - from);
    }

    [Fact]
    public async Task Uses_civil_seven_day_horizon_across_october_fall_back_dst()
    {
        // Europe/Lisbon switches from WEST (+01:00) to WET (+00:00) on 2026-10-25.
        // 7 civil days from 2026-10-19 00:00 WEST (2026-10-18T23:00Z) end at 2026-10-26 00:00 WET (169h).
        var now = DateTimeOffset.Parse("2026-10-18T23:00:00+00:00");
        var expectedHorizonUtc = DateTimeOffset.Parse("2026-10-26T00:00:00+00:00");
        var lateSlot = DateTimeOffset.Parse("2026-10-25T23:30:00+00:00");
        var machine = Guid.NewGuid();
        var practitioner = Guid.NewGuid();
        var svc = new PublicService(Guid.NewGuid(), "Sessão 20m", 20, machine);

        var (sut, _, slots, target) = CreateSut(
            now,
            "Europe/Lisbon",
            [new PublicEquipmentAvailability(machine, "Cabine", null, false, null, null)],
            [svc],
            [new PublicPractitioner(practitioner, "Ana")]
        );

        var ranges = new List<(DateTimeOffset From, DateTimeOffset To)>();
        slots
            .Setup(x =>
                x.SearchManyAsync(
                    target.ClinicId,
                    It.IsAny<IReadOnlyList<Guid>>(),
                    svc.Id,
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<DateTimeOffset>(),
                    OnlineBookingService.StepMinutes,
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<
                Guid,
                IReadOnlyList<Guid>,
                Guid,
                DateTimeOffset,
                DateTimeOffset,
                int,
                CancellationToken
            >((_, _, _, from, to, _, _) => ranges.Add((from, to)))
            .ReturnsAsync(
                (
                    Guid _,
                    IReadOnlyList<Guid> _,
                    Guid _,
                    DateTimeOffset from,
                    DateTimeOffset to,
                    int _,
                    CancellationToken _
                ) =>
                {
                    var items =
                        lateSlot >= from && lateSlot.AddMinutes(20) <= to
                            ? new[] { new AvailableSlot(practitioner, lateSlot, lateSlot.AddMinutes(20)) }
                            : Array.Empty<AvailableSlot>();
                    return new Dictionary<Guid, SlotSearchResult>
                    {
                        [practitioner] = new(items, "Europe/Lisbon", false),
                    };
                }
            );

        var result = await sut.GetEquipmentAvailabilityAsync(target, CancellationToken.None);

        Assert.All(ranges, r => Assert.True(r.To - r.From <= TimeSpan.FromDays(7)));
        Assert.Equal(expectedHorizonUtc, ranges[^1].To);
        var item = Assert.Single(result);
        Assert.Equal(lateSlot, item.NextFreeStartsAtUtc);
        Assert.Equal(svc.Id, item.ServiceId);
    }
}
