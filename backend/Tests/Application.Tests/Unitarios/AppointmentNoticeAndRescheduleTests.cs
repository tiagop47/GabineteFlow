using System.Reflection;
using System.Security.Claims;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Api.Controllers;
using GabineteFlow.Api.Team;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Services;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class AppointmentNoticeAndRescheduleTests
{
    private static readonly DateTimeOffset Now = new(2031, 4, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid RescheduleTemplateId = Guid.NewGuid();
    private static readonly Guid CancellationTemplateId = Guid.NewGuid();

    private static AppointmentNotificationContext NotificationContext(
        AppointmentEvent @event,
        DateTimeOffset? startsAt = null,
        string? phone = "+351912345678",
        string? email = "cliente@example.pt",
        string channel = "sms",
        bool smsEnabled = true,
        bool emailEnabled = true,
        bool smsAllowed = true,
        bool sendingEnabled = true,
        bool licensed = true,
        bool smsLicensed = true,
        bool includeTemplate = true,
        bool templateActive = true,
        string practitionerName = "Dra. Sofia"
    )
    {
        var clinicId = Guid.NewGuid();
        var settings = new CommunicationSettings(clinicId, Now);
        settings.Change(
            smsEnabled,
            emailEnabled,
            "Gabinete",
            null,
            null,
            24,
            includeTemplate ? RescheduleTemplateId : null,
            includeTemplate ? CancellationTemplateId : null,
            null,
            null,
            Now
        );
        var templates = new Dictionary<Guid, TemplateFacts>();
        if (includeTemplate)
        {
            templates[RescheduleTemplateId] = new(
                RescheduleTemplateId,
                channel,
                channel == "email" ? "Marcação reagendada" : null,
                "Nova hora {{hora_consulta}} com {{profissional}}.",
                templateActive
            );
            templates[CancellationTemplateId] = new(
                CancellationTemplateId,
                channel,
                channel == "email" ? "Marcação cancelada" : null,
                "Marcação cancelada.",
                templateActive
            );
        }
        return new AppointmentNotificationContext(
            @event,
            new AppointmentFacts(
                Guid.NewGuid(),
                clinicId,
                Guid.NewGuid(),
                Guid.NewGuid(),
                startsAt ?? Now.AddDays(2),
                2,
                "Fisioterapia"
            ),
            settings,
            templates,
            new NotificationRecipient("Ana Costa", phone, email, true, smsAllowed, true),
            "Gabinete Centro",
            practitionerName,
            TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon"),
            Now,
            sendingEnabled,
            licensed,
            smsLicensed,
            EmailLicensed: true
        );
    }

    [Fact]
    public void Cancel_with_ready_sms_template_and_valid_mobile_reports_scheduled_sms()
    {
        var context = NotificationContext(AppointmentEvent.Cancelled);
        var plan = AppointmentNotificationPlanner.Plan(context);

        var outcome = AppointmentNotificationPlanner.DescribeOutcome(
            AppointmentEvent.Cancelled,
            context.Appointment.StartsAt,
            Now,
            plan,
            context.Settings,
            context.Templates,
            smsReady: true,
            emailReady: false
        );

        Assert.Equal("sms", outcome.Channel);
        Assert.Equal("scheduled", outcome.Status);
        Assert.Null(outcome.Reason);
    }

    [Fact]
    public void Cancel_without_template_reports_no_template()
    {
        var context = NotificationContext(AppointmentEvent.Cancelled, includeTemplate: false);
        var plan = AppointmentNotificationPlanner.Plan(context);

        var outcome = AppointmentNotificationPlanner.DescribeOutcome(
            AppointmentEvent.Cancelled,
            context.Appointment.StartsAt,
            Now,
            plan,
            context.Settings,
            context.Templates,
            smsReady: true,
            emailReady: true
        );

        Assert.Equal("none", outcome.Status);
        Assert.Equal("no_template", outcome.Reason);
    }

    [Fact]
    public void Cancel_with_opted_out_client_reports_opted_out()
    {
        var context = NotificationContext(AppointmentEvent.Cancelled, smsAllowed: false);
        var plan = AppointmentNotificationPlanner.Plan(context);

        var outcome = AppointmentNotificationPlanner.DescribeOutcome(
            AppointmentEvent.Cancelled,
            context.Appointment.StartsAt,
            Now,
            plan,
            context.Settings,
            context.Templates,
            smsReady: true,
            emailReady: true
        );

        Assert.Equal("sms", outcome.Channel);
        Assert.Equal("none", outcome.Status);
        Assert.Equal("opted_out", outcome.Reason);
    }

    [Fact]
    public void Cancel_without_valid_mobile_reports_no_phone()
    {
        var context = NotificationContext(AppointmentEvent.Cancelled, phone: "212345678");
        var plan = AppointmentNotificationPlanner.Plan(context);

        var outcome = AppointmentNotificationPlanner.DescribeOutcome(
            AppointmentEvent.Cancelled,
            context.Appointment.StartsAt,
            Now,
            plan,
            context.Settings,
            context.Templates,
            smsReady: true,
            emailReady: true
        );

        Assert.Equal("sms", outcome.Channel);
        Assert.Equal("none", outcome.Status);
        Assert.Equal("no_phone", outcome.Reason);
    }

    [Fact]
    public void Cancel_with_sms_disabled_in_settings_reports_sms_disabled()
    {
        var context = NotificationContext(AppointmentEvent.Cancelled, smsEnabled: false);
        var plan = AppointmentNotificationPlanner.Plan(context);

        var outcome = AppointmentNotificationPlanner.DescribeOutcome(
            AppointmentEvent.Cancelled,
            context.Appointment.StartsAt,
            Now,
            plan,
            context.Settings,
            context.Templates,
            smsReady: true,
            emailReady: true
        );

        Assert.Equal("sms", outcome.Channel);
        Assert.Equal("none", outcome.Status);
        Assert.Equal("sms_disabled", outcome.Reason);
    }

    [Fact]
    public void Cancel_with_sms_gateway_not_ready_while_email_ready_reports_sms_disabled()
    {
        var context = NotificationContext(AppointmentEvent.Cancelled, sendingEnabled: true);
        var plan = AppointmentNotificationPlanner.Plan(context);

        var outcome = AppointmentNotificationPlanner.DescribeOutcome(
            AppointmentEvent.Cancelled,
            context.Appointment.StartsAt,
            Now,
            plan,
            context.Settings,
            context.Templates,
            smsReady: false,
            emailReady: true
        );

        Assert.Equal("sms", outcome.Channel);
        Assert.Equal("none", outcome.Status);
        Assert.Equal("sms_disabled", outcome.Reason);
    }

    [Fact]
    public void Cancel_without_communications_licence_reports_not_licensed()
    {
        var context = NotificationContext(AppointmentEvent.Cancelled, licensed: false);
        var plan = AppointmentNotificationPlanner.Plan(context);

        var outcome = AppointmentNotificationPlanner.DescribeOutcome(
            AppointmentEvent.Cancelled,
            context.Appointment.StartsAt,
            Now,
            plan,
            context.Settings,
            context.Templates,
            smsReady: true,
            emailReady: true
        );

        Assert.Equal("none", outcome.Status);
        Assert.Equal("not_licensed", outcome.Reason);
    }

    [Fact]
    public void Cancel_past_appointment_reports_past_appointment()
    {
        var context = NotificationContext(AppointmentEvent.Cancelled, startsAt: Now.AddHours(-1));
        var plan = AppointmentNotificationPlanner.Plan(context);

        var outcome = AppointmentNotificationPlanner.DescribeOutcome(
            AppointmentEvent.Cancelled,
            context.Appointment.StartsAt,
            Now,
            plan,
            context.Settings,
            context.Templates,
            smsReady: true,
            emailReady: true
        );

        Assert.Equal("none", outcome.Status);
        Assert.Equal("past_appointment", outcome.Reason);
    }

    [Fact]
    public void Reschedule_reflects_new_practitioner_name_and_reports_scheduled()
    {
        var context = NotificationContext(AppointmentEvent.Rescheduled, practitionerName: "Dr. Bruno Mendes");
        var plan = AppointmentNotificationPlanner.Plan(context);
        var message = Assert.Single(
            plan.Messages,
            m => m.MessageType == AppointmentNotificationPlanner.Reschedule
        );
        var outcome = AppointmentNotificationPlanner.DescribeOutcome(
            AppointmentEvent.Rescheduled,
            context.Appointment.StartsAt,
            Now,
            plan,
            context.Settings,
            context.Templates,
            smsReady: true,
            emailReady: false
        );

        Assert.Contains("Dr. Bruno Mendes", message.Content);
        Assert.Equal("sms", outcome.Channel);
        Assert.Equal("scheduled", outcome.Status);
    }

    [Fact]
    public async Task Cancel_and_reschedule_controller_actions_attach_recorded_notice_for_both_views()
    {
        var clinicId = Guid.NewGuid();
        var appointmentId = Guid.NewGuid();
        var view = new AppointmentView(
            appointmentId,
            Guid.NewGuid(),
            "Cliente",
            Guid.NewGuid(),
            "Consulta",
            Guid.NewGuid(),
            "Dra. Sofia",
            Now.AddDays(2),
            Now.AddDays(2).AddMinutes(45),
            40m,
            AppointmentStatus.Cancelled,
            2,
            null
        );
        var clinicService = new Mock<IClinicApplicationService>();
        clinicService
            .Setup(x =>
                x.TransitionAsync(
                    It.IsAny<ClinicContext>(),
                    appointmentId,
                    1,
                    AppointmentStatus.Cancelled,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(view);
        clinicService
            .Setup(x =>
                x.RescheduleAsync(
                    It.IsAny<ClinicContext>(),
                    appointmentId,
                    2,
                    It.IsAny<RescheduleAppointment>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(view with { Status = AppointmentStatus.Scheduled, Version = 3 });

        var outcomes = new AppointmentNotificationOutcome();
        outcomes.Record(appointmentId, AppointmentEvent.Cancelled, PlannedNoticeOutcome.Scheduled("sms"));
        var access = new AgendaAccessContext { OwnAgendaOnly = true, PractitionerId = view.PractitionerId };
        var controller = new AppointmentsController(
            clinicService.Object,
            clinicService.Object,
            new ClinicContext(clinicId, "actor"),
            null!,
            null!,
            access,
            outcomes
        )
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
        controller.Request.Headers.IfMatch = "\"1\"";

        var cancelResult = await controller.Cancel(appointmentId, default);
        var cancelOk = Assert.IsType<OkObjectResult>(cancelResult.Result);
        var personal = Assert.IsType<PersonalAppointmentView>(cancelOk.Value);
        Assert.Equal(new AppointmentNotice("sms", "scheduled", null), personal.Notice);

        controller.Request.Headers.IfMatch = "\"2\"";
        var rescheduleResult = await controller.Reschedule(
            appointmentId,
            new RescheduleAppointment(Now.AddDays(2).ToString("O"), 60),
            default
        );
        var rescheduleOk = Assert.IsType<OkObjectResult>(rescheduleResult.Result);
        var personalRescheduled = Assert.IsType<PersonalAppointmentView>(rescheduleOk.Value);
        Assert.Equal(new AppointmentNotice(null, "none", "no_schedule_change"), personalRescheduled.Notice);
    }

    [Fact]
    public void Create_member_validation_defaults_to_practitioner_and_validates_explicit_roles()
    {
        var clinicId = Guid.NewGuid();

        var (_, _, defaultRole) = TeamAdministrationService.ValidateCreateRequest(
            new CreateTeamMember("Ana", "ana", "Password1234567!", EstablishmentId: clinicId)
        );
        Assert.Equal(EstablishmentRole.Practitioner, defaultRole);

        var (_, _, receptionRole) = TeamAdministrationService.ValidateCreateRequest(
            new CreateTeamMember(
                "Rita",
                "rita",
                "Password1234567!",
                EstablishmentId: clinicId,
                Role: "Reception"
            )
        );
        Assert.Equal(EstablishmentRole.Reception, receptionRole);

        var (_, _, adminRole) = TeamAdministrationService.ValidateCreateRequest(
            new CreateTeamMember(
                "Carlos",
                "carlos",
                "Password1234567!",
                EstablishmentId: clinicId,
                Role: "Admin"
            )
        );
        Assert.Equal(EstablishmentRole.Admin, adminRole);

        Assert.Throws<DomainException>(() =>
            TeamAdministrationService.ValidateCreateRequest(
                new CreateTeamMember(
                    "Bad",
                    "bad",
                    "Password1234567!",
                    EstablishmentId: clinicId,
                    Role: "Owner"
                )
            )
        );
        Assert.Throws<DomainException>(() =>
            TeamAdministrationService.ValidateCreateRequest(
                new CreateTeamMember("Bad", "bad", "Password1234567!", EstablishmentId: clinicId, Role: "1")
            )
        );
        Assert.Throws<DomainException>(() =>
            TeamAdministrationService.ValidateCreateRequest(
                new CreateTeamMember(
                    "NoClinic",
                    "noclinic",
                    "Password1234567!",
                    EstablishmentId: null,
                    Role: "Reception"
                )
            )
        );
    }

    [Fact]
    public async Task Appointment_application_validates_and_forwards_optional_practitioner_on_reschedule()
    {
        var store = new Mock<IAppointmentRepository>(MockBehavior.Strict);
        var app = new AppointmentApplication(store.Object, TimeProvider.System);
        var context = new ClinicContext(Guid.NewGuid(), "actor");
        var appointmentId = Guid.NewGuid();
        var nextPractitionerId = Guid.NewGuid();
        var startsAt = Now.AddDays(3);

        await Assert.ThrowsAsync<DomainException>(() =>
            app.RescheduleAsync(
                context,
                appointmentId,
                1,
                new RescheduleAppointment(startsAt.ToString("O"), 45, Guid.Empty),
                default
            )
        );

        var expected = new AppointmentView(
            appointmentId,
            Guid.NewGuid(),
            "Cliente",
            Guid.NewGuid(),
            "Serviço",
            nextPractitionerId,
            "Dr. Bruno",
            startsAt,
            startsAt.AddMinutes(45),
            35m,
            AppointmentStatus.Scheduled,
            2,
            null
        );
        store
            .Setup(x =>
                x.RescheduleAppointmentAsync(
                    context,
                    appointmentId,
                    1,
                    startsAt,
                    45,
                    nextPractitionerId,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(expected);

        var actual = await app.RescheduleAsync(
            context,
            appointmentId,
            1,
            new RescheduleAppointment(startsAt.ToString("O"), 45, nextPractitionerId),
            default
        );
        Assert.Equal(nextPractitionerId, actual.PractitionerId);
    }

    [Fact]
    public async Task Employee_access_filter_forbids_practitioner_rescheduling_to_colleague()
    {
        var ownPractitionerId = Guid.NewGuid();
        var colleaguePractitionerId = Guid.NewGuid();
        var clinicId = Guid.NewGuid();
        var orgId = Guid.NewGuid();

        var resolver = new Mock<IActiveStaffProfileResolver>();
        resolver
            .Setup(x => x.ResolveAsync("user-1", clinicId, orgId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ActiveStaffProfile(Guid.NewGuid(), ownPractitionerId, []));

        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(
                new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, "user-1"),
                        new Claim(ClaimTypes.Role, "Practitioner"),
                    ],
                    "test"
                )
            ),
        };
        httpContext.Request.Method = HttpMethods.Post;
        httpContext.Features.Set(
            new EstablishmentExecutionContext(
                orgId,
                clinicId,
                "user-1",
                "Practitioner",
                new HashSet<string> { "Core" },
                "Member"
            )
        );

        var method = typeof(AppointmentsController).GetMethod(
            nameof(AppointmentsController.Reschedule),
            BindingFlags.Public | BindingFlags.Instance
        )!;
        var descriptor = new ControllerActionDescriptor { MethodInfo = method };
        var scope = new AgendaAccessContext();
        var filter = new EmployeeAccessFilter(resolver.Object, new ClinicContext(clinicId, "user-1"), scope);

        var forbiddenContext = new ActionExecutingContext(
            new ActionContext(httpContext, new RouteData(), descriptor),
            [],
            new Dictionary<string, object?>
            {
                ["request"] = new RescheduleAppointment(
                    Now.AddDays(2).ToString("O"),
                    45,
                    colleaguePractitionerId
                ),
            },
            controller: new object()
        );
        var invoked = false;
        await filter.OnActionExecutionAsync(
            forbiddenContext,
            () =>
            {
                invoked = true;
                return Task.FromResult<ActionExecutedContext>(null!);
            }
        );
        Assert.False(invoked);
        Assert.IsType<ForbidResult>(forbiddenContext.Result);

        var allowedContext = new ActionExecutingContext(
            new ActionContext(httpContext, new RouteData(), descriptor),
            [],
            new Dictionary<string, object?>
            {
                ["request"] = new RescheduleAppointment(Now.AddDays(2).ToString("O"), 45, ownPractitionerId),
            },
            controller: new object()
        );
        await filter.OnActionExecutionAsync(
            allowedContext,
            () =>
            {
                invoked = true;
                return Task.FromResult<ActionExecutedContext>(null!);
            }
        );
        Assert.True(invoked);
        Assert.Null(allowedContext.Result);
    }
}
