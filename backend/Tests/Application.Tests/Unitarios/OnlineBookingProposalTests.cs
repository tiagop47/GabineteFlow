using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Services;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class OnlineBookingProposalTests
{
    private static readonly DateTimeOffset FixedNow = new(2030, 5, 1, 9, 0, 0, TimeSpan.Zero);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return now;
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
    public async Task Proposal_slots_reuses_published_availability_and_preserves_lisbon_dst_day_boundaries()
    {
        var clinic = Guid.NewGuid();
        var appointmentId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var practitionerId = Guid.NewGuid();
        var equipmentId = Guid.NewGuid();

        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        var store = new Mock<IClinicRepository>(MockBehavior.Strict);
        var slots = new Mock<ISlotRepository>(MockBehavior.Strict);

        booking
            .Setup(x => x.GetProposalSlotTargetAsync(clinic, appointmentId, It.IsAny<CancellationToken>()))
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
                    FixedNow.AddHours(20)
                )
            );
        var settings = new OnlineBookingSettings(clinic, "clinica");
        settings.Update(true, "clinica", 2, 30, [serviceId], null, null);
        booking.Setup(x => x.GetSettingsAsync(clinic, It.IsAny<CancellationToken>())).ReturnsAsync(settings);
        booking
            .Setup(x => x.GetClinicAsync(clinic, It.IsAny<CancellationToken>()))
            .ReturnsAsync(("Clínica", "Europe/Lisbon"));
        booking
            .Setup(x => x.ListBookablePractitionersAsync(clinic, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PublicPractitioner(practitionerId, "Ana Silva")]);
        booking
            .Setup(x =>
                x.ListServicesAsync(
                    clinic,
                    It.Is<IReadOnlyList<Guid>>(ids => ids.Count == 1 && ids[0] == serviceId),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([new PublicService(serviceId, "Fisioterapia", 30, equipmentId)]);

        // 2030-05-02 in Europe/Lisbon is WEST (+01:00): day runs from 2030-05-01T23:00:00Z to 2030-05-02T23:00:00Z.
        var expectedFrom = new DateTimeOffset(2030, 5, 1, 23, 0, 0, TimeSpan.Zero);
        var expectedTo = new DateTimeOffset(2030, 5, 2, 23, 0, 0, TimeSpan.Zero);
        var offeredStart = new DateTimeOffset(2030, 5, 2, 9, 0, 0, TimeSpan.Zero);
        var offeredEnd = offeredStart.AddMinutes(30);

        slots
            .Setup(x =>
                x.SearchManyAsync(
                    clinic,
                    It.Is<IReadOnlyList<Guid>>(ids => ids.Count == 1 && ids[0] == practitionerId),
                    serviceId,
                    expectedFrom,
                    expectedTo,
                    15,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new Dictionary<Guid, SlotSearchResult>
                {
                    [practitionerId] = new(
                        [new AvailableSlot(practitionerId, offeredStart, offeredEnd)],
                        "Europe/Lisbon",
                        false
                    ),
                }
            );

        var sut = CreateOnlineBooking(booking.Object, store.Object, slots.Object, new FixedClock(FixedNow));

        var result = await sut.GetProposalSlotsAsync(clinic, appointmentId, "2030-05-02", default);

        var slot = Assert.Single(result);
        Assert.Equal(practitionerId, slot.PractitionerId);
        Assert.Equal("Ana Silva", slot.PractitionerName);
        Assert.Equal(offeredStart, slot.StartsAt);
        Assert.Equal(offeredEnd, slot.EndsAt);
        Assert.Equal(equipmentId, slot.EquipmentId);
    }

    [Fact]
    public async Task Proposal_slots_rejects_anonymous_expired_and_invalid_date()
    {
        var clinic = Guid.NewGuid();
        var appointmentId = Guid.NewGuid();
        var booking = new Mock<IOnlineBookingRepository>();
        var sut = CreateOnlineBooking(
            booking.Object,
            Mock.Of<IClinicRepository>(),
            Mock.Of<ISlotRepository>(),
            new FixedClock(FixedNow)
        );

        await Assert.ThrowsAsync<DomainException>(() =>
            sut.GetProposalSlotsAsync(clinic, appointmentId, "02-05-2030", default)
        );

        booking
            .Setup(x => x.GetProposalSlotTargetAsync(clinic, appointmentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new OnlineRequestSlotTarget(
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    null,
                    true,
                    AppointmentStatus.Scheduled,
                    "Online",
                    false,
                    true,
                    false,
                    FixedNow.AddHours(10)
                )
            );
        await Assert.ThrowsAsync<ConflictException>(() =>
            sut.GetProposalSlotsAsync(clinic, appointmentId, "2030-05-02", default)
        );

        booking
            .Setup(x => x.GetProposalSlotTargetAsync(clinic, appointmentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new OnlineRequestSlotTarget(
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    null,
                    true,
                    AppointmentStatus.Scheduled,
                    "Online",
                    true,
                    true,
                    false,
                    FixedNow.AddMinutes(-1)
                )
            );
        await Assert.ThrowsAsync<ConflictException>(() =>
            sut.GetProposalSlotsAsync(clinic, appointmentId, "2030-05-02", default)
        );
    }

    [Fact]
    public async Task Service_validates_proposal_version_and_iso_offset_before_repository()
    {
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        var sut = CreateOnlineBooking(
            booking.Object,
            Mock.Of<IClinicRepository>(),
            Mock.Of<ISlotRepository>(),
            new FixedClock(FixedNow)
        );
        var context = new ClinicContext(Guid.NewGuid(), "staff-1");
        var target = new PublicBookingTarget(context.ClinicId, Guid.NewGuid());
        var id = Guid.NewGuid();

        await Assert.ThrowsAsync<DomainException>(() =>
            sut.ProposeAsync(context, id, 1, new ProposeOnlineRequest("2030-05-02T10:00:00"), default)
        );
        await Assert.ThrowsAsync<DomainException>(() =>
            sut.ProposeAsync(context, id, 0, new ProposeOnlineRequest("2030-05-02T10:00:00Z"), default)
        );
        await Assert.ThrowsAsync<DomainException>(() =>
            sut.AcceptProposalAsync(target, "owner", id, 0, _ => Task.FromResult(true), default)
        );
        await Assert.ThrowsAsync<DomainException>(() =>
            sut.DeclineProposalAsync(target, "owner", id, 0, _ => Task.FromResult(true), default)
        );
        booking.VerifyNoOtherCalls();
    }

    [Fact]
    public void Notification_interceptor_suppresses_cancel_for_pending_requests_and_emits_booked_on_accept()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=localhost;Database=unused")
            .Options;
        using var db = new ApplicationDbContext(options);

        var clinic = Guid.NewGuid();
        var patient = new Patient(clinic, "Pessoa Fictícia", FixedNow);
        var service = new Service(clinic, "Consulta", 30, 25);
        var practitioner = new Practitioner(clinic, "Ana");

        // 1. Proposing on a pending request emits no notification.
        var proposed = Appointment.Schedule(
            clinic,
            patient,
            service,
            practitioner,
            FixedNow.AddHours(6),
            null,
            null,
            null
        );
        proposed.MarkOnlineRequest(FixedNow, "owner-1");
        db.Attach(proposed);
        proposed.ProposeAlternative(FixedNow.AddHours(20), FixedNow.AddHours(20).AddMinutes(30), FixedNow);
        Assert.Empty(AppointmentNotificationInterceptor.Changes(db));

        // 2. Staff cancelling a pending request with a proposal must NOT emit Cancelled.
        db.ChangeTracker.Clear();
        var closedByStaff = Appointment.Schedule(
            clinic,
            patient,
            service,
            practitioner,
            FixedNow.AddHours(6),
            null,
            null,
            null
        );
        closedByStaff.MarkOnlineRequest(FixedNow, "owner-1");
        closedByStaff.ProposeAlternative(
            FixedNow.AddHours(20),
            FixedNow.AddHours(20).AddMinutes(30),
            FixedNow
        );
        db.Attach(closedByStaff);
        closedByStaff.Transition(AppointmentStatus.Cancelled, FixedNow.AddMinutes(5));
        Assert.Empty(AppointmentNotificationInterceptor.Changes(db));

        // 3. Portal owner accepting a proposal emits Booked (reusing existing approval notification path).
        db.ChangeTracker.Clear();
        var accepted = Appointment.Schedule(
            clinic,
            patient,
            service,
            practitioner,
            FixedNow.AddHours(6),
            null,
            null,
            null
        );
        accepted.MarkOnlineRequest(FixedNow, "owner-1");
        accepted.ProposeAlternative(FixedNow.AddHours(20), FixedNow.AddHours(20).AddMinutes(30), FixedNow);
        db.Attach(accepted);
        accepted.AcceptProposal(1, FixedNow.AddMinutes(10));
        var bookedChange = Assert.Single(AppointmentNotificationInterceptor.Changes(db));
        Assert.Equal(AppointmentEvent.Booked, bookedChange.Event);
        Assert.Equal(FixedNow.AddHours(20), bookedChange.Appointment.StartsAt);

        // 4. Cancelling an already-accepted booking STILL emits Cancelled.
        db.ChangeTracker.Clear();
        db.Attach(accepted);
        accepted.Transition(AppointmentStatus.Cancelled, FixedNow.AddMinutes(15));
        var cancelChange = Assert.Single(AppointmentNotificationInterceptor.Changes(db));
        Assert.Equal(AppointmentEvent.Cancelled, cancelChange.Event);
    }
}
