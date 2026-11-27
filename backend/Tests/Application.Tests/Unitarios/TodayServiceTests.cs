using System.Text.Json;
using GabineteFlow.Api.Controllers;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class TodayServiceTests
{
    private static readonly Guid Clinic = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 7, 15, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Day = new(2026, 7, 15);
    private readonly Mock<IClinicApplicationService> clinic = new();
    private readonly Mock<IClinicRepository> clinics = new();
    private readonly Mock<IOnlineBookingRepository> booking = new();
    private readonly Mock<ICashOpeningRepository> cashStore = new();
    private readonly Mock<ICommunicationsService> communications = new();
    private readonly FixedClock clock = new(Now);

    public TodayServiceTests()
    {
        var workspace = new WorkspaceView(Clinic, "Gabinete", "Europe/Lisbon");
        clinic.Setup(x => x.GetWorkspaceAsync(Clinic, It.IsAny<CancellationToken>())).ReturnsAsync(workspace);
        clinics
            .Setup(x => x.GetWorkspaceAsync(Clinic, It.IsAny<CancellationToken>()))
            .ReturnsAsync(workspace);
        clinic
            .Setup(x =>
                x.ListAppointmentsAsync(
                    Clinic,
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([]);
        clinic.Setup(x => x.XdContactIssuesAsync(Clinic, It.IsAny<CancellationToken>())).ReturnsAsync([]);
        booking
            .Setup(x => x.ListPendingAsync(Clinic, It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        cashStore
            .Setup(x =>
                x.GetStatusAsync(
                    Clinic,
                    It.IsAny<DateOnly>(),
                    It.IsAny<TimeZoneInfo>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(Opened(true));
        communications
            .Setup(x => x.GetHealthAsync(Clinic, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Health());
    }

    [Fact]
    public async Task The_clinic_day_uses_the_workspace_time_zone_and_counts_each_state()
    {
        var appointments = new[]
        {
            Appointment("Scheduled", new DateTimeOffset(2026, 7, 15, 10, 0, 0, TimeSpan.FromHours(1)), 45),
            Appointment("Confirmed", new DateTimeOffset(2026, 7, 15, 12, 0, 0, TimeSpan.FromHours(1)), 45),
            Appointment("Completed", new DateTimeOffset(2026, 7, 15, 8, 0, 0, TimeSpan.FromHours(1)), 45),
            Appointment("Cancelled", new DateTimeOffset(2026, 7, 15, 16, 0, 0, TimeSpan.FromHours(1)), 45),
        };
        clinic
            .Setup(x =>
                x.ListAppointmentsAsync(
                    Clinic,
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(appointments);

        var result = await Service().GetAsync(Clinic, "Reception", Modules("Core"), default);

        Assert.Equal(Day, result.Date);
        Assert.Equal("Europe/Lisbon", result.TimeZone);
        Assert.Equal(4, result.Agenda.Total);
        Assert.Equal(1, result.Agenda.PendingConfirmation);
        Assert.Equal(1, result.Agenda.Confirmed);
        Assert.Equal(1, result.Agenda.Completed);
        // 10:00 is already running at 10:00 local, 12:00 is still ahead, 08:00 is over, 16:00 is cancelled.
        Assert.Equal(2, result.Agenda.Remaining);
        clinic.Verify(
            x =>
                x.ListAppointmentsAsync(
                    Clinic,
                    It.Is<string>(from =>
                        DateTimeOffset.Parse(from) == new DateTimeOffset(2026, 7, 14, 23, 0, 0, TimeSpan.Zero)
                    ),
                    It.Is<string>(to =>
                        DateTimeOffset.Parse(to) == new DateTimeOffset(2026, 7, 15, 23, 0, 0, TimeSpan.Zero)
                    ),
                    null,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task Reception_sees_operational_items_but_never_communications()
    {
        clinic
            .Setup(x =>
                x.ListAppointmentsAsync(
                    Clinic,
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([Appointment("Scheduled", Now.AddHours(1), 45)]);
        booking
            .Setup(x => x.ListPendingAsync(Clinic, It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Pending(), Pending()]);
        clinic
            .Setup(x => x.XdContactIssuesAsync(Clinic, It.IsAny<CancellationToken>()))
            .ReturnsAsync([Issue()]);
        cashStore
            .Setup(x =>
                x.GetStatusAsync(
                    Clinic,
                    It.IsAny<DateOnly>(),
                    It.IsAny<TimeZoneInfo>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(Opened(false));

        var result = await Service()
            .GetAsync(Clinic, "Reception", Modules("Core", "OnlineBooking", "Communications"), default);

        var kinds = result.Attention.Select(x => x.Kind).ToArray();
        Assert.Equal(["online-requests", "appointments-to-confirm", "xd-contacts", "cash-not-open"], kinds);
        Assert.Equal(2, result.Attention[0].Count);
        Assert.Equal(1, result.Attention[1].Count);
        Assert.Equal(1, result.Attention[2].Count);
        communications.Verify(
            x => x.GetHealthAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Admin_sees_message_problems_but_online_requests_need_the_licensed_module()
    {
        communications
            .Setup(x => x.GetHealthAsync(Clinic, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Health(failed: 1, overdue: 2, unknown: 3));

        var result = await Service().GetAsync(Clinic, "Admin", Modules("Core", "Communications"), default);

        var problem = Assert.Single(result.Attention, x => x.Kind == "communication-problems");
        Assert.Equal(6, problem.Count);
        Assert.DoesNotContain(result.Attention, x => x.Kind == "online-requests");
        booking.Verify(
            x =>
                x.ListPendingAsync(
                    It.IsAny<Guid>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task Practitioner_only_receives_the_confirmation_of_their_own_agenda()
    {
        clinic
            .Setup(x =>
                x.ListAppointmentsAsync(
                    Clinic,
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([Appointment("Scheduled", Now.AddHours(1), 45)]);
        clinic
            .Setup(x => x.XdContactIssuesAsync(Clinic, It.IsAny<CancellationToken>()))
            .ReturnsAsync([Issue()]);
        cashStore
            .Setup(x =>
                x.GetStatusAsync(
                    Clinic,
                    It.IsAny<DateOnly>(),
                    It.IsAny<TimeZoneInfo>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(Opened(false));

        var result = await Service()
            .GetAsync(Clinic, "Practitioner", Modules("Core", "OnlineBooking", "Communications"), default);

        Assert.Equal(["appointments-to-confirm"], result.Attention.Select(x => x.Kind));
        communications.Verify(
            x => x.GetHealthAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
        booking.Verify(
            x =>
                x.ListPendingAsync(
                    It.IsAny<Guid>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        cashStore.Verify(
            x =>
                x.GetStatusAsync(
                    It.IsAny<Guid>(),
                    It.IsAny<DateOnly>(),
                    It.IsAny<TimeZoneInfo>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task An_empty_day_with_nothing_pending_has_no_attention_items()
    {
        var result = await Service().GetAsync(Clinic, "Admin", Modules("Core"), default);

        Assert.Empty(result.Attention);
        Assert.Equal(0, result.Agenda.Total);
        Assert.Equal(0, result.Agenda.Remaining);
    }

    [Fact]
    public async Task Today_does_not_return_financial_or_administrative_fields()
    {
        clinic
            .Setup(x =>
                x.ListAppointmentsAsync(
                    Clinic,
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([Appointment("Scheduled", Now.AddHours(1), 45)]);

        var result = await Service().GetAsync(Clinic, "Practitioner", Modules("Core"), default);
        var json = JsonSerializer.SerializeToElement(
            result,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)
        );
        var item = Assert.Single(json.GetProperty("agenda").GetProperty("appointments").EnumerateArray());
        Assert.Equal("Paciente", item.GetProperty("patientName").GetString());
        Assert.Equal(
            new[]
            {
                "endsAt",
                "hasPreIntake",
                "id",
                "patientName",
                "practitionerId",
                "practitionerName",
                "preIntakePending",
                "serviceName",
                "startsAt",
                "status",
            },
            item.EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray()
        );
    }

    [Fact]
    public async Task Missing_authorized_context_is_rejected_before_reading_the_day()
    {
        var controller = new TodayController(Service(), new ClinicContext(Clinic, "actor"))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

        var result = await controller.Get(default);

        Assert.IsType<ForbidResult>(result.Result);
        clinic.Verify(x => x.GetWorkspaceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Direct_counts_are_not_capped_by_the_pending_and_issue_lists()
    {
        var queries = new Mock<ITodayQueries>();
        queries
            .Setup(x => x.CountPendingOnlineRequestsAsync(Clinic, It.IsAny<CancellationToken>()))
            .ReturnsAsync(201);
        queries
            .Setup(x => x.CountXdContactIssuesAsync(Clinic, It.IsAny<CancellationToken>()))
            .ReturnsAsync(101);

        var result = await Service(queries.Object)
            .GetAsync(Clinic, "Reception", Modules("Core", "OnlineBooking"), default);

        Assert.Contains(result.Attention, x => x.Kind == "online-requests" && x.Count == 201);
        Assert.Contains(result.Attention, x => x.Kind == "xd-contacts" && x.Count == 101);
        booking.Verify(
            x =>
                x.ListPendingAsync(
                    It.IsAny<Guid>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        clinic.Verify(
            x => x.XdContactIssuesAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    private TodayService Service(ITodayQueries? queries = null) =>
        new(
            clinic.Object,
            new OnlineBookingService(booking.Object, clinics.Object, Mock.Of<ISlotRepository>(), clock),
            new CashOpeningService(cashStore.Object, clinics.Object, clock),
            communications.Object,
            clock,
            queries
        );

    private static HashSet<string> Modules(params string[] codes) => new(codes);

    private static AppointmentView Appointment(string status, DateTimeOffset startsAt, int minutes) =>
        new(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Paciente",
            Guid.NewGuid(),
            "Consulta",
            Guid.NewGuid(),
            "Ana",
            startsAt,
            startsAt.AddMinutes(minutes),
            35m,
            Enum.Parse<AppointmentStatus>(status),
            1,
            null
        );

    private static PendingOnlineRequest Pending() =>
        new(
            Guid.NewGuid(),
            1,
            Now.AddHours(1),
            Now.AddHours(2),
            Guid.NewGuid(),
            "Pedido",
            "912000000",
            null,
            "Consulta",
            "Ana"
        );

    private static XdContactIssueView Issue() =>
        new(Guid.NewGuid(), Guid.NewGuid(), "Paciente", default, default, null, null);

    private static CashOpeningStatus Opened(bool opened) =>
        new(Day, opened, opened ? 100m : null, null, null, null, false);

    private static CommunicationsHealthDto Health(int failed = 0, int overdue = 0, int unknown = 0) =>
        new(
            "Off",
            false,
            null,
            null,
            100,
            overdue,
            unknown,
            failed,
            Array.Empty<CommunicationFailureCount>(),
            Array.Empty<string>()
        );

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
