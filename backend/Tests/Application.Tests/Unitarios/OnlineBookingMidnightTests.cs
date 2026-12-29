using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Mappers;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Services;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class OnlineBookingMidnightTests
{
    // Monday 2026-01-05; Europe/Lisbon is on WET (UTC+0) in January, so local and UTC clocks agree.
    private static readonly DateTimeOffset Now = new(2026, 1, 5, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset DayEndUtc = new(2026, 1, 7, 0, 0, 0, TimeSpan.Zero);

    private sealed class FixedClock(DateTimeOffset? now = null) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now ?? Now;
    }

    private sealed record Fixture(
        OnlineBookingPublicCatalogService Sut,
        Mock<IOnlineBookingRepository> Booking,
        Mock<IClinicRepository> Store,
        Mock<ISlotRepository> Slots,
        PublicBookingTarget Target,
        Guid ServiceId,
        Guid PractitionerId,
        List<(DateTimeOffset From, DateTimeOffset To)> Searches
    );

    private static Fixture CreateSut(bool slotIsFree, DateTimeOffset? now = null, int maxDaysAhead = 30)
    {
        var effectiveNow = now ?? Now;
        var clinicId = Guid.NewGuid();
        var orgId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var practitionerId = Guid.NewGuid();
        var patientId = Guid.NewGuid();
        var settings = new OnlineBookingSettings(clinicId, "meia-noite");
        settings.Update(true, "meia-noite", 0, maxDaysAhead, [serviceId], null);

        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        booking
            .Setup(x => x.GetSettingsAsync(clinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        booking
            .Setup(x => x.GetClinicAsync(clinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(("Clínica", "Europe/Lisbon"));
        booking
            .Setup(x => x.ListBookablePractitionersAsync(clinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PublicPractitioner(practitionerId, "Ana")]);

        var store = new Mock<IClinicRepository>(MockBehavior.Strict);
        var searches = new List<(DateTimeOffset From, DateTimeOffset To)>();
        var slots = new Mock<ISlotRepository>(MockBehavior.Strict);
        slots
            .Setup(x =>
                x.SearchManyAsync(
                    clinicId,
                    It.IsAny<IReadOnlyList<Guid>>(),
                    serviceId,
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
            >((_, _, _, from, to, _, _) => searches.Add((from, to)))
            .ReturnsAsync(
                (
                    Guid _,
                    IReadOnlyList<Guid> ids,
                    Guid _,
                    DateTimeOffset from,
                    DateTimeOffset to,
                    int _,
                    CancellationToken _
                ) =>
                    ids.ToDictionary(
                        id => id,
                        id => new SlotSearchResult(
                            slotIsFree && from.AddMinutes(30) <= to
                                ? [new AvailableSlot(id, from, from.AddMinutes(30))]
                                : [],
                            "Europe/Lisbon",
                            false
                        )
                    )
            );

        if (slotIsFree)
        {
            booking
                .Setup(x =>
                    x.ExecuteRequestAsync(
                        clinicId,
                        It.IsAny<string>(),
                        It.IsAny<string>(),
                        effectiveNow,
                        It.IsAny<Func<Task<It.IsAnyType>>>(),
                        It.IsAny<Func<It.IsAnyType, Task<OnlineBookingReceipt>>>(),
                        It.IsAny<CancellationToken>()
                    )
                )
                .Returns(
                    new InvocationFunc(invocation =>
                    {
                        var prepare = (Delegate)invocation.Arguments[4];
                        var commit = (Delegate)invocation.Arguments[5];
                        return RunTwoPhaseAsync(prepare, commit);
                    })
                );
            booking
                .Setup(x =>
                    x.CountPendingByPhoneAsync(
                        clinicId,
                        "912345678",
                        effectiveNow,
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(0);
            booking
                .Setup(x =>
                    x.CreateUnverifiedPatientAsync(
                        clinicId,
                        "Maria Silva",
                        "912345678",
                        null,
                        effectiveNow,
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(patientId);
            store
                .Setup(x =>
                    x.ReplayAsync(
                        new ClinicContext(clinicId, OnlineBookingService.Actor),
                        It.IsAny<string>(),
                        It.IsAny<string>(),
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync((CreatedAppointment?)null);
            store
                .Setup(x =>
                    x.AddAppointmentAsync(
                        new ClinicContext(clinicId, OnlineBookingService.Actor),
                        patientId,
                        serviceId,
                        practitionerId,
                        It.IsAny<string>(),
                        It.IsAny<string>(),
                        It.IsAny<Func<Patient, Service, Practitioner, Appointment>>(),
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(
                    (
                        ClinicContext _,
                        Guid _,
                        Guid _,
                        Guid _,
                        string _,
                        string _,
                        Func<Patient, Service, Practitioner, Appointment> build,
                        CancellationToken _
                    ) =>
                    {
                        var patient = new Patient(clinicId, "Maria Silva", Now, null, "912345678");
                        var svc = new Service(clinicId, "Avaliação", 30, 25);
                        var prac = new Practitioner(clinicId, "Ana");
                        var created = build(patient, svc, prac);
                        return new CreatedAppointment(created.ToDto(patient.Name, prac.Name), false);
                    }
                );
        }
        else
        {
            booking
                .Setup(x =>
                    x.ExecuteRequestAsync(
                        clinicId,
                        It.IsAny<string>(),
                        It.IsAny<string>(),
                        effectiveNow,
                        It.IsAny<Func<Task<It.IsAnyType>>>(),
                        It.IsAny<Func<It.IsAnyType, Task<OnlineBookingReceipt>>>(),
                        It.IsAny<CancellationToken>()
                    )
                )
                .Returns(
                    new InvocationFunc(invocation =>
                    {
                        var prepare = (Delegate)invocation.Arguments[4];
                        return AwaitPrepareAsync((Task)prepare.DynamicInvoke()!);

                        static async Task<OnlineBookingReceipt> AwaitPrepareAsync(Task task)
                        {
                            await task;
                            throw new InvalidOperationException("unreachable");
                        }
                    })
                );
        }

        async Task<OnlineBookingReceipt> RunTwoPhaseAsync(Delegate prepare, Delegate commit)
        {
            var prepareTask = (Task)prepare.DynamicInvoke()!;
            await prepareTask;
            var prepared = prepareTask.GetType().GetProperty("Result")!.GetValue(prepareTask)!;
            return await (Task<OnlineBookingReceipt>)commit.DynamicInvoke(prepared)!;
        }

        var sut = new OnlineBookingPublicCatalogService(
            booking.Object,
            booking.Object,
            new AppointmentApplication(store.Object, new FixedClock(effectiveNow)),
            slots.Object,
            new FixedClock(effectiveNow)
        );
        return new Fixture(
            sut,
            booking,
            store,
            slots,
            new PublicBookingTarget(clinicId, orgId),
            serviceId,
            practitionerId,
            searches
        );
    }

    private static OnlineBookingRequest Request(Fixture f, DateTimeOffset start, string phone) =>
        new(f.ServiceId, f.PractitionerId, start.ToString("O"), "Maria Silva", phone, null, true);

    [Fact]
    public async Task Request_accepts_a_slot_ending_exactly_at_clinic_midnight()
    {
        var f = CreateSut(slotIsFree: true);
        var start = DayEndUtc.AddMinutes(-30); // 23:30 Europe/Lisbon, ends 00:00.

        var receipt = await f.Sut.RequestAsync(f.Target, Request(f, start, "912345678"), "key-ok", default);

        Assert.Equal("Avaliação", receipt.ServiceName);
        Assert.Equal(start, receipt.StartsAt);
        Assert.Equal(DayEndUtc, receipt.EndsAt);
        Assert.Equal(2, f.Searches.Count); // prepare + commit recheck
        Assert.All(f.Searches, search => Assert.Equal(DayEndUtc, search.To));
    }

    [Fact]
    public async Task Request_rejects_a_slot_crossing_clinic_midnight_at_the_day_boundary()
    {
        var f = CreateSut(slotIsFree: false);
        var start = DayEndUtc.AddMinutes(-15); // 23:45 Europe/Lisbon would end 00:15 next day.

        await Assert.ThrowsAsync<ConflictException>(() =>
            f.Sut.RequestAsync(f.Target, Request(f, start, "912345679"), "key-bad", default)
        );

        var search = Assert.Single(f.Searches);
        Assert.Equal(start, search.From);
        Assert.Equal(DayEndUtc, search.To);
    }

    [Fact]
    public async Task Request_uses_clinic_midnight_when_lisbon_is_on_summer_time()
    {
        var f = CreateSut(slotIsFree: true, now: new DateTimeOffset(2026, 7, 6, 10, 0, 0, TimeSpan.Zero));
        // Europe/Lisbon is UTC+1 in July: 2026-07-07 00:00 local is 2026-07-06 23:00Z.
        var dayEndUtc = new DateTimeOffset(2026, 7, 6, 23, 0, 0, TimeSpan.Zero);
        var start = dayEndUtc.AddMinutes(-15); // 23:45 local, would end 00:15 local.

        await Assert.ThrowsAsync<ConflictException>(() =>
            f.Sut.RequestAsync(f.Target, Request(f, start, "912345680"), "key-summer", default)
        );

        var search = Assert.Single(f.Searches);
        Assert.Equal(start, search.From);
        Assert.Equal(dayEndUtc, search.To);
    }

    [Fact]
    public async Task Request_rejects_a_slot_ending_after_the_booking_horizon()
    {
        var now = new DateTimeOffset(2026, 7, 6, 10, 10, 0, TimeSpan.Zero);
        var f = CreateSut(slotIsFree: true, now: now, maxDaysAhead: 1);
        var latest = now.AddDays(1);
        var start = latest.AddMinutes(-10); // 10:00, but a 30-minute slot ends at 10:30 > 10:10.

        await Assert.ThrowsAsync<ConflictException>(() =>
            f.Sut.RequestAsync(f.Target, Request(f, start, "912345681"), "key-horizon", default)
        );

        var search = Assert.Single(f.Searches);
        Assert.Equal(start, search.From);
        Assert.Equal(latest, search.To);
    }

    [Fact]
    public async Task Request_rejects_an_unaligned_start_before_searching()
    {
        var f = CreateSut(slotIsFree: false);
        var start = Now.AddDays(1).AddMinutes(7);

        var exception = await Assert.ThrowsAsync<DomainException>(() =>
            f.Sut.RequestAsync(f.Target, Request(f, start, "912345682"), "key-unaligned", default)
        );

        Assert.Contains("15 minutos", exception.Message);
        Assert.Empty(f.Searches);
    }
}
