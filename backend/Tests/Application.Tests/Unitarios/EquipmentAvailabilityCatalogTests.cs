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
        public override DateTimeOffset GetUtcNow()
        {
            return now;
        }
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
            booking.Object,
            appointments.Object,
            slots.Object,
            new FixedTime(now)
        );
        return (sut, booking, slots, new PublicBookingTarget(clinicId, orgId));
    }

    [Fact]
    public async Task Batches_all_active_machines_in_one_call_using_each_shortest_published_service()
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

        var calls = new List<Guid[]>();
        slots
            .Setup(x =>
                x.FirstByServiceAsync(
                    target.ClinicId,
                    It.IsAny<IReadOnlyList<Guid>>(),
                    It.IsAny<IReadOnlyList<Guid>>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<DateTimeOffset>(),
                    OnlineBookingService.StepMinutes,
                    It.IsAny<CancellationToken>(),
                    true
                )
            )
            .Callback<
                Guid,
                IReadOnlyList<Guid>,
                IReadOnlyList<Guid>,
                DateTimeOffset,
                DateTimeOffset,
                int,
                CancellationToken,
                bool
            >((_, _, serviceIds, _, _, _, _, _) => calls.Add(serviceIds.ToArray()))
            .ReturnsAsync(
                (
                    Guid _,
                    IReadOnlyList<Guid> pIds,
                    IReadOnlyList<Guid> serviceIds,
                    DateTimeOffset from,
                    DateTimeOffset _,
                    int _,
                    CancellationToken _,
                    bool _
                ) =>
                    serviceIds.ToDictionary(
                        id => id,
                        id => new AvailableSlot(
                            pIds[0],
                            from.AddHours(1),
                            from.AddHours(1).AddMinutes(id == svcA15.Id ? 15 : 20)
                        )
                    )
            );

        var result = await sut.GetEquipmentAvailabilityAsync(target, CancellationToken.None);

        var searched = Assert.Single(calls);
        Assert.Equal([svcA15.Id, svcB20.Id], searched);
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
        Assert.Equal(3, result.Count);
        Assert.Equal(svcA15.Id, result[0].ServiceId);
        Assert.Equal(now.AddHours(1), result[0].NextFreeStartsAtUtc);
        Assert.Equal(svcB20.Id, result[1].ServiceId);
        Assert.Equal(now.AddHours(1), result[1].NextFreeStartsAtUtc);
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
                x.FirstByServiceAsync(
                    target.ClinicId,
                    It.IsAny<IReadOnlyList<Guid>>(),
                    It.IsAny<IReadOnlyList<Guid>>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<DateTimeOffset>(),
                    OnlineBookingService.StepMinutes,
                    It.IsAny<CancellationToken>(),
                    true
                )
            )
            .Callback<
                Guid,
                IReadOnlyList<Guid>,
                IReadOnlyList<Guid>,
                DateTimeOffset,
                DateTimeOffset,
                int,
                CancellationToken,
                bool
            >((_, _, _, from, to, _, _, _) => ranges.Add((from, to)))
            .ReturnsAsync(new Dictionary<Guid, AvailableSlot>());

        await sut.GetEquipmentAvailabilityAsync(target, CancellationToken.None);

        var (from, to) = Assert.Single(ranges);
        Assert.Equal(now, from);
        Assert.Equal(expectedHorizonUtc, to);
        Assert.Equal(TimeSpan.FromHours(167), to - from);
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
                x.FirstByServiceAsync(
                    target.ClinicId,
                    It.IsAny<IReadOnlyList<Guid>>(),
                    It.IsAny<IReadOnlyList<Guid>>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<DateTimeOffset>(),
                    OnlineBookingService.StepMinutes,
                    It.IsAny<CancellationToken>(),
                    true
                )
            )
            .Callback<
                Guid,
                IReadOnlyList<Guid>,
                IReadOnlyList<Guid>,
                DateTimeOffset,
                DateTimeOffset,
                int,
                CancellationToken,
                bool
            >((_, _, _, from, to, _, _, _) => ranges.Add((from, to)))
            .ReturnsAsync(
                (
                    Guid _,
                    IReadOnlyList<Guid> _,
                    IReadOnlyList<Guid> serviceIds,
                    DateTimeOffset from,
                    DateTimeOffset to,
                    int _,
                    CancellationToken _,
                    bool _
                ) =>
                {
                    var found = new Dictionary<Guid, AvailableSlot>();
                    if (
                        serviceIds.Contains(svc.Id)
                        && lateSlot >= from
                        && lateSlot.AddMinutes(svc.DurationMinutes) <= to
                    )
                    {
                        found[svc.Id] = new AvailableSlot(
                            practitioner,
                            lateSlot,
                            lateSlot.AddMinutes(svc.DurationMinutes)
                        );
                    }

                    return found;
                }
            );

        var result = await sut.GetEquipmentAvailabilityAsync(target, CancellationToken.None);

        Assert.All(ranges, r => Assert.True(r.To - r.From <= TimeSpan.FromDays(7)));
        Assert.Equal(expectedHorizonUtc, ranges[^1].To);
        var item = Assert.Single(result);
        Assert.Equal(lateSlot, item.NextFreeStartsAtUtc);
        Assert.Equal(svc.Id, item.ServiceId);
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
    public async Task Batches_multiple_machines_across_october_fall_back_dst_omitting_resolved_services()
    {
        var now = DateTimeOffset.Parse("2026-10-18T23:00:00+00:00");
        var chunk1End = DateTimeOffset.Parse("2026-10-25T23:00:00+00:00");
        var expectedHorizonUtc = DateTimeOffset.Parse("2026-10-26T00:00:00+00:00");

        var machineA = Guid.NewGuid();
        var machineB = Guid.NewGuid();
        var machineC = Guid.NewGuid();
        var machineMaint = Guid.NewGuid();
        var practitioner = Guid.NewGuid();

        var svcA = new PublicService(Guid.NewGuid(), "A 20m", 20, machineA);
        var svcB = new PublicService(Guid.NewGuid(), "B 30m", 30, machineB);
        var svcC = new PublicService(Guid.NewGuid(), "C 45m", 45, machineC);

        var slotA = DateTimeOffset.Parse("2026-10-19T10:00:00+00:00");
        var slotB = DateTimeOffset.Parse("2026-10-25T22:45:00+00:00"); // Straddles chunk1End (23:00Z).
        var slotC = DateTimeOffset.Parse("2026-10-25T23:15:00+00:00"); // In the 169th hour.

        var machines = new[]
        {
            new PublicEquipmentAvailability(machineA, "Máquina A", null, false, null, null),
            new PublicEquipmentAvailability(machineB, "Máquina B", null, false, null, null),
            new PublicEquipmentAvailability(machineC, "Máquina C", null, false, null, null),
            new PublicEquipmentAvailability(machineMaint, "Máquina M", null, true, null, null),
        };

        var (sut, _, slots, target) = CreateSut(
            now,
            "Europe/Lisbon",
            machines,
            [svcA, svcB, svcC],
            [new PublicPractitioner(practitioner, "Ana")]
        );

        var calls = new List<(Guid[] ServiceIds, DateTimeOffset From, DateTimeOffset To)>();
        slots
            .Setup(x =>
                x.FirstByServiceAsync(
                    target.ClinicId,
                    It.IsAny<IReadOnlyList<Guid>>(),
                    It.IsAny<IReadOnlyList<Guid>>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<DateTimeOffset>(),
                    OnlineBookingService.StepMinutes,
                    It.IsAny<CancellationToken>(),
                    true
                )
            )
            .Callback<
                Guid,
                IReadOnlyList<Guid>,
                IReadOnlyList<Guid>,
                DateTimeOffset,
                DateTimeOffset,
                int,
                CancellationToken,
                bool
            >((_, _, serviceIds, from, to, _, _, _) => calls.Add((serviceIds.ToArray(), from, to)))
            .ReturnsAsync(
                (
                    Guid _,
                    IReadOnlyList<Guid> _,
                    IReadOnlyList<Guid> serviceIds,
                    DateTimeOffset from,
                    DateTimeOffset to,
                    int _,
                    CancellationToken _,
                    bool _
                ) =>
                {
                    var found = new Dictionary<Guid, AvailableSlot>();
                    foreach (var (svc, start) in new[] { (svcA, slotA), (svcB, slotB), (svcC, slotC) })
                    {
                        if (
                            serviceIds.Contains(svc.Id)
                            && start >= from
                            && start.AddMinutes(svc.DurationMinutes) <= to
                        )
                        {
                            found[svc.Id] = new AvailableSlot(
                                practitioner,
                                start,
                                start.AddMinutes(svc.DurationMinutes)
                            );
                        }
                    }

                    return found;
                }
            );

        var result = await sut.GetEquipmentAvailabilityAsync(target, CancellationToken.None);

        Assert.Equal(2, calls.Count);
        Assert.Equal([svcA.Id, svcB.Id, svcC.Id], calls[0].ServiceIds);
        Assert.Equal(now, calls[0].From);
        Assert.Equal(chunk1End, calls[0].To);
        Assert.Equal([svcB.Id, svcC.Id], calls[1].ServiceIds);
        Assert.Equal(DateTimeOffset.Parse("2026-10-25T22:15:00+00:00"), calls[1].From);
        Assert.Equal(expectedHorizonUtc, calls[1].To);
        Assert.All(calls, c => Assert.True(c.To - c.From <= TimeSpan.FromDays(7)));

        Assert.Equal(4, result.Count);
        Assert.Equal((slotA, svcA.Id), (result[0].NextFreeStartsAtUtc, result[0].ServiceId));
        Assert.Equal((slotB, svcB.Id), (result[1].NextFreeStartsAtUtc, result[1].ServiceId));
        Assert.Equal((slotC, svcC.Id), (result[2].NextFreeStartsAtUtc, result[2].ServiceId));
        Assert.Null(result[3].NextFreeStartsAtUtc);
        Assert.Null(result[3].ServiceId);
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
    public async Task Skips_slot_search_when_no_machine_is_eligible_or_window_cannot_fit_service()
    {
        var machineMaint = Guid.NewGuid();
        var practitioner = Guid.NewGuid();
        var svc = new PublicService(Guid.NewGuid(), "Sessão 60m", 60, machineMaint);

        var (maintSut, _, maintSlots, maintTarget) = CreateSut(
            DateTimeOffset.Parse("2026-11-09T09:00:00+00:00"),
            "Europe/Lisbon",
            [new PublicEquipmentAvailability(machineMaint, "Máquina M", null, true, null, null)],
            [svc],
            [new PublicPractitioner(practitioner, "Ana")]
        );
        var maintResult = await maintSut.GetEquipmentAvailabilityAsync(maintTarget, CancellationToken.None);
        var maintItem = Assert.Single(maintResult);
        Assert.Null(maintItem.NextFreeStartsAtUtc);
        Assert.Null(maintItem.ServiceId);
        maintSlots.Verify(
            x =>
                x.FirstByServiceAsync(
                    It.IsAny<Guid>(),
                    It.IsAny<IReadOnlyList<Guid>>(),
                    It.IsAny<IReadOnlyList<Guid>>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>(),
                    true
                ),
            Times.Never
        );

        // 2026-11-09T23:30Z leaves only 30 minutes before civil midnight, shorter than the 60m service.
        var machineActive = Guid.NewGuid();
        var longSvc = new PublicService(Guid.NewGuid(), "Sessão 60m", 60, machineActive);
        var orgId = Guid.NewGuid();
        var clinicId = Guid.NewGuid();
        var shortSettings = new OnlineBookingSettings(clinicId, "loja-curta");
        shortSettings.Update(true, "loja-curta", 167, 7, [longSvc.Id], null, null, false);
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        booking
            .Setup(x => x.GetSettingsAsync(clinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(shortSettings);
        booking
            .Setup(x => x.ListPublishedEquipmentStateAsync(clinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new PublicEquipmentAvailability(machineActive, "Máquina A", null, false, null, null),
            ]);
        booking
            .Setup(x => x.GetClinicAsync(clinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(("Loja Curta", "Europe/Lisbon"));
        booking
            .Setup(x =>
                x.ListServicesAsync(clinicId, It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync([longSvc]);
        booking
            .Setup(x => x.ListBookablePractitionersAsync(clinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PublicPractitioner(practitioner, "Ana")]);
        var shortSlots = new Mock<ISlotRepository>(MockBehavior.Strict);
        var shortSut = new OnlineBookingPublicCatalogService(
            booking.Object,
            booking.Object,
            new Mock<IAppointmentApplication>(MockBehavior.Loose).Object,
            shortSlots.Object,
            new FixedTime(DateTimeOffset.Parse("2026-11-09T00:30:00+00:00"))
        );

        var shortResult = await shortSut.GetEquipmentAvailabilityAsync(
            new PublicBookingTarget(clinicId, orgId),
            CancellationToken.None
        );

        var shortItem = Assert.Single(shortResult);
        Assert.Null(shortItem.NextFreeStartsAtUtc);
        Assert.Null(shortItem.ServiceId);
        shortSlots.Verify(
            x =>
                x.FirstByServiceAsync(
                    It.IsAny<Guid>(),
                    It.IsAny<IReadOnlyList<Guid>>(),
                    It.IsAny<IReadOnlyList<Guid>>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>(),
                    true
                ),
            Times.Never
        );
    }
}
