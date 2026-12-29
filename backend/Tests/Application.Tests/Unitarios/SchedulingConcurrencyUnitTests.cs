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

public sealed class SchedulingConcurrencyUnitTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);
    private readonly ClinicContext context = new(Guid.NewGuid(), "reception-1");

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return Now;
        }
    }

    private static OnlineBookingService CreateOnlineBooking(
        IOnlineBookingRepository booking,
        IClinicRepository store,
        ISlotRepository slots,
        TimeProvider clock
    ) =>
        new(
            new OnlineBookingConfigurationService(booking, store),
            new OnlineBookingRequestsService(
                booking,
                booking,
                booking,
                new AppointmentApplication(store, clock),
                slots,
                clock
            ),
            new OnlineBookingPortalRequestsService(booking, clock),
            new OnlineBookingPublicCatalogService(
                booking,
                booking,
                new AppointmentApplication(store, clock),
                slots,
                clock
            )
        );

    [Fact]
    public async Task Online_approve_with_existing_patient_delegates_atomically_without_stale_pre_reads()
    {
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        var store = new Mock<IClinicRepository>(MockBehavior.Strict);
        var slots = new Mock<ISlotRepository>(MockBehavior.Strict);
        var appointmentId = Guid.NewGuid();
        var chosenPatientId = Guid.NewGuid();
        var expected = Appointment
            .Schedule(
                context.ClinicId,
                new Patient(context.ClinicId, "Cliente Existente", Now),
                new Service(context.ClinicId, "Consulta", 30, 25),
                new Practitioner(context.ClinicId, "Ana"),
                Now.AddHours(2),
                null,
                null,
                null
            )
            .ToDto("Cliente Existente", "Ana");
        store
            .Setup(x => x.ApproveOnlineAppointmentAsync(context, appointmentId, 1, chosenPatientId, default))
            .ReturnsAsync(expected);

        var service = CreateOnlineBooking(booking.Object, store.Object, slots.Object, new FixedClock());
        var actual = await service.ApproveAsync(context, appointmentId, 1, chosenPatientId, default);

        Assert.Same(expected, actual);
        store.Verify(
            x => x.ApproveOnlineAppointmentAsync(context, appointmentId, 1, chosenPatientId, default),
            Times.Once
        );
        store.VerifyNoOtherCalls();
        booking.VerifyNoOtherCalls();
    }

    [Fact]
    public void UseExistingPatient_and_Schedule_reject_anonymized_patients()
    {
        var original = new Patient(context.ClinicId, "Novo Pedido", Now);
        var anonymized = new Patient(context.ClinicId, "Paciente Original", Now);
        anonymized.Anonymize(PatientPrivacyService.AnonymizedName);
        var service = new Service(context.ClinicId, "Consulta", 30, 20);
        var practitioner = new Practitioner(context.ClinicId, "Maria");

        var pending = Appointment.Schedule(
            context.ClinicId,
            original,
            service,
            practitioner,
            Now.AddHours(2),
            null,
            null,
            null
        );
        pending.MarkOnlineRequest(Now);

        Assert.Throws<ConflictException>(() => pending.UseExistingPatient(anonymized));
        Assert.Throws<DomainException>(() =>
            Appointment.Schedule(
                context.ClinicId,
                anonymized,
                service,
                practitioner,
                Now.AddHours(2),
                null,
                null,
                null
            )
        );
    }

    [Fact]
    public async Task Schedule_uses_fresh_locked_service_equipment_and_rejects_inactive_participants()
    {
        var store = new Mock<IAppointmentRepository>(MockBehavior.Strict);
        var app = new AppointmentApplication(store.Object, new FixedClock());
        var patient = new Patient(context.ClinicId, "Ana", Now);
        var machine = Guid.NewGuid();
        var freshService = new Service(context.ClinicId, "Laser", 30, 40, equipmentId: machine);
        var practitioner = new Practitioner(context.ClinicId, "Maria");
        var request = new ScheduleAppointment(
            patient.Id,
            freshService.Id,
            practitioner.Id,
            Now.AddHours(1).ToString("O")
        );

        Appointment? built = null;
        store
            .Setup(x => x.ReplayAsync(context, "k1", It.IsAny<string>(), default))
            .ReturnsAsync((CreatedAppointment?)null);
        store
            .Setup(x =>
                x.AddAppointmentAsync(
                    context,
                    patient.Id,
                    freshService.Id,
                    practitioner.Id,
                    "k1",
                    It.IsAny<string>(),
                    It.IsAny<Func<Patient, Service, Practitioner, Appointment>>(),
                    default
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
                    built = build(patient, freshService, practitioner);
                    return new CreatedAppointment(built.ToDto(patient.Name, practitioner.Name), false);
                }
            );

        await app.ScheduleAsync(context, request, "k1", default);

        Assert.NotNull(built);
        Assert.Equal(machine, built!.EquipmentId);
        store.Verify(x => x.ReplayAsync(context, "k1", It.IsAny<string>(), default), Times.Once);
        store.Verify(
            x =>
                x.AddAppointmentAsync(
                    context,
                    patient.Id,
                    freshService.Id,
                    practitioner.Id,
                    "k1",
                    It.IsAny<string>(),
                    It.IsAny<Func<Patient, Service, Practitioner, Appointment>>(),
                    default
                ),
            Times.Once
        );
        store.VerifyNoOtherCalls();

        // If the freshly locked service was deactivated concurrently, the build delegate rejects it.
        var inactiveService = new Service(context.ClinicId, "Laser", 30, 40, equipmentId: machine);
        inactiveService.Deactivate();
        store
            .Setup(x => x.ReplayAsync(context, "k2", It.IsAny<string>(), default))
            .ReturnsAsync((CreatedAppointment?)null);
        store
            .Setup(x =>
                x.AddAppointmentAsync(
                    context,
                    patient.Id,
                    inactiveService.Id,
                    practitioner.Id,
                    "k2",
                    It.IsAny<string>(),
                    It.IsAny<Func<Patient, Service, Practitioner, Appointment>>(),
                    default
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
                    var created = build(patient, inactiveService, practitioner);
                    return new CreatedAppointment(created.ToDto(patient.Name, practitioner.Name), false);
                }
            );

        await Assert.ThrowsAsync<DomainException>(() =>
            app.ScheduleAsync(context, request with { ServiceId = inactiveService.Id }, "k2", default)
        );
    }

    [Fact]
    public async Task Initial_online_booking_settings_creation_requires_version_zero()
    {
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        var store = new Mock<IClinicRepository>(MockBehavior.Strict);
        var slots = new Mock<ISlotRepository>(MockBehavior.Strict);
        booking
            .Setup(x => x.GetSettingsAsync(context.ClinicId, default))
            .ReturnsAsync((OnlineBookingSettings?)null);

        var service = CreateOnlineBooking(booking.Object, store.Object, slots.Object, new FixedClock());

        await Assert.ThrowsAsync<StaleVersionException>(() =>
            service.SaveSettingsAsync(
                context,
                new SaveOnlineBookingSettings(false, "clinica-faro", 12, 30, [], null, 1),
                default
            )
        );
        booking.Verify(x => x.GetSettingsAsync(context.ClinicId, default), Times.Once);
        booking.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Public_booking_searches_the_team_outside_the_commit_and_rechecks_only_the_chosen_practitioner()
    {
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        var store = new Mock<IClinicRepository>(MockBehavior.Strict);
        var slots = new Mock<ISlotRepository>(MockBehavior.Strict);
        var target = new PublicBookingTarget(context.ClinicId, context.ClinicId);
        var serviceId = Guid.NewGuid();
        var practitionerId = Guid.NewGuid();
        var otherPractitionerId = Guid.NewGuid();
        var unverifiedPatientId = Guid.NewGuid();
        var start = Now.AddHours(24);
        var settings = new OnlineBookingSettings(context.ClinicId, "clinica-faro");
        settings.Update(true, "clinica-faro", 0, 30, [serviceId], null);

        var inCommit = false;
        var searches = new List<(bool InCommit, Guid[] Practitioners)>();
        var phoneCheckRanInCommit = false;

        booking.Setup(x => x.GetSettingsAsync(context.ClinicId, default)).ReturnsAsync(settings);
        booking
            .Setup(x => x.GetClinicAsync(context.ClinicId, default))
            .ReturnsAsync(("Clínica", "Europe/Lisbon"));
        booking
            .Setup(x => x.ListBookablePractitionersAsync(context.ClinicId, default))
            .ReturnsAsync([
                new PublicPractitioner(practitionerId, "Ana"),
                new PublicPractitioner(otherPractitionerId, "Rui"),
            ]);
        slots
            .Setup(x =>
                x.SearchManyAsync(
                    context.ClinicId,
                    It.IsAny<IReadOnlyList<Guid>>(),
                    serviceId,
                    start,
                    start.AddHours(12),
                    15,
                    default
                )
            )
            .Callback(
                (
                    Guid _,
                    IReadOnlyList<Guid> ids,
                    Guid _,
                    DateTimeOffset _,
                    DateTimeOffset _,
                    int _,
                    CancellationToken _
                ) => searches.Add((inCommit, ids.ToArray()))
            )
            .ReturnsAsync(
                new Dictionary<Guid, SlotSearchResult>
                {
                    [practitionerId] = new(
                        [new AvailableSlot(practitionerId, start, start.AddMinutes(30))],
                        "Europe/Lisbon",
                        false
                    ),
                    [otherPractitionerId] = new([], "Europe/Lisbon", false),
                }
            );
        booking
            .Setup(x => x.CountPendingByPhoneAsync(context.ClinicId, "912345678", Now, default))
            .Callback(() => phoneCheckRanInCommit = inCommit)
            .ReturnsAsync(0);
        booking
            .Setup(x =>
                x.CreateUnverifiedPatientAsync(
                    context.ClinicId,
                    "Maria Silva",
                    "912345678",
                    null,
                    Now,
                    default
                )
            )
            .ReturnsAsync(unverifiedPatientId);
        store
            .Setup(x =>
                x.ReplayAsync(
                    new ClinicContext(context.ClinicId, OnlineBookingService.Actor),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    default
                )
            )
            .ReturnsAsync((CreatedAppointment?)null);
        store
            .Setup(x =>
                x.AddAppointmentAsync(
                    new ClinicContext(context.ClinicId, OnlineBookingService.Actor),
                    unverifiedPatientId,
                    serviceId,
                    practitionerId,
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<Func<Patient, Service, Practitioner, Appointment>>(),
                    default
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
                    var patient = new Patient(context.ClinicId, "Maria Silva", Now, null, "912345678");
                    var svc = new Service(context.ClinicId, "Avaliação", 30, 25);
                    var prac = new Practitioner(context.ClinicId, "Ana");
                    var created = build(patient, svc, prac);
                    Assert.True(created.PendingApproval);
                    return new CreatedAppointment(created.ToDto(patient.Name, prac.Name), false);
                }
            );
        booking
            .Setup(x =>
                x.ExecuteRequestAsync(
                    context.ClinicId,
                    "req-key",
                    It.IsAny<string>(),
                    Now,
                    It.IsAny<Func<Task<It.IsAnyType>>>(),
                    It.IsAny<Func<It.IsAnyType, Task<OnlineBookingReceipt>>>(),
                    default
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

        async Task<OnlineBookingReceipt> RunTwoPhaseAsync(Delegate prepare, Delegate commit)
        {
            inCommit = false;
            var prepareTask = (Task)prepare.DynamicInvoke()!;
            await prepareTask;
            var prepared = prepareTask.GetType().GetProperty("Result")!.GetValue(prepareTask)!;
            inCommit = true;
            try
            {
                return await (Task<OnlineBookingReceipt>)commit.DynamicInvoke(prepared)!;
            }
            finally
            {
                inCommit = false;
            }
        }

        var online = CreateOnlineBooking(booking.Object, store.Object, slots.Object, new FixedClock());
        var receipt = await online.RequestAsync(
            target,
            new OnlineBookingRequest(
                serviceId,
                null,
                start.ToString("O"),
                "Maria Silva",
                "912 345 678",
                null,
                true
            ),
            "req-key",
            default
        );

        Assert.Equal("Avaliação", receipt.ServiceName);
        Assert.Equal(
            [practitionerId, otherPractitionerId],
            Assert.Single(searches, x => !x.InCommit).Practitioners
        );
        Assert.Equal([practitionerId], Assert.Single(searches, x => x.InCommit).Practitioners);
        Assert.True(phoneCheckRanInCommit);
    }
}
