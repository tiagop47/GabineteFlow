using System.Security.Claims;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;

namespace GabineteFlow.Api.Team;

// Default deny for employees. New controllers do not become employee-visible automatically.
public sealed class EmployeeAccessFilter(
    IActiveStaffProfileResolver profiles,
    ClinicContext context,
    AgendaAccessContext scope
) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext action, ActionExecutionDelegate next)
    {
        var user = action.HttpContext.User;
        if (!user.IsInRole("Practitioner") || user.IsInRole("Admin") || user.IsInRole("Reception"))
        {
            await next();
            return;
        }

        scope.OwnAgendaOnly = true;
        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        var organizationId = action.HttpContext.Features.Get<EstablishmentExecutionContext>()?.OrganizationId;
        var descriptor = (ControllerActionDescriptor)action.ActionDescriptor;
        var permission = descriptor
            .MethodInfo.GetCustomAttributes(typeof(EmployeeAccessAttribute), false)
            .Cast<EmployeeAccessAttribute>()
            .SingleOrDefault();
        if (permission?.Operation == EmployeeOperation.Session)
        {
            await next();
            return;
        }
        if (permission is null)
        {
            action.Result = new ForbidResult();
            return;
        }
        var profile = await profiles.ResolveAsync(
            userId ?? "",
            context.ClinicId,
            organizationId,
            action.HttpContext.RequestAborted
        );
        scope.PractitionerId = profile?.PractitionerId;
        scope.StaffMemberId = profile?.StaffMemberId;
        if (profile is null)
        {
            action.Result = new ObjectResult(
                new ProblemDetails
                {
                    Status = 403,
                    Title = "A conta não está associada a um profissional ativo neste gabinete.",
                    Extensions = { ["code"] = "StaffProfileRequired" },
                }
            )
            {
                StatusCode = 403,
            };
            return;
        }

        var read = HttpMethods.IsGet(action.HttpContext.Request.Method);
        var allowed = permission.Operation switch
        {
            EmployeeOperation.Read or EmployeeOperation.ReadOwnAvailability => read,
            EmployeeOperation.ReadTeamAgenda => read
                && (
                    profile.Has(StaffPermissions.TeamAgenda) || profile.Has(StaffPermissions.TeamAgendaBilled)
                ),
            EmployeeOperation.ScheduleOwn or EmployeeOperation.ManageOwn or EmployeeOperation.ReceiveClient =>
                HttpMethods.IsPost(action.HttpContext.Request.Method),
            EmployeeOperation.OwnPatientsClinical => read
                || HttpMethods.IsPost(action.HttpContext.Request.Method)
                || HttpMethods.IsPut(action.HttpContext.Request.Method),
            EmployeeOperation.CreatePatient or EmployeeOperation.SearchPatientOptions => HttpMethods.IsPost(
                action.HttpContext.Request.Method
            ),
            _ => false,
        };
        if (!allowed)
        {
            action.Result = new ForbidResult();
            return;
        }
        if (
            permission.Operation == EmployeeOperation.ScheduleOwn
            && (
                !action.ActionArguments.TryGetValue("request", out var value)
                || value is not ScheduleAppointment booking
                || booking.PractitionerId != scope.PractitionerId
            )
        )
        {
            action.Result = new ForbidResult();
            return;
        }
        if (
            permission.Operation == EmployeeOperation.ManageOwn
            && action.ActionArguments.TryGetValue("request", out var manageValue)
            && manageValue is RescheduleAppointment reschedule
            && reschedule.PractitionerId is Guid targetPractitioner
            && targetPractitioner != scope.PractitionerId
        )
        {
            action.Result = new ForbidResult();
            return;
        }
        if (
            permission.Operation == EmployeeOperation.ReadOwnAvailability
            && (
                !action.ActionArguments.TryGetValue("practitionerId", out var id)
                || id is not Guid requested
                || requested != scope.PractitionerId
            )
        )
        {
            action.Result = new NotFoundResult();
            return;
        }

        if (permission.Operation == EmployeeOperation.ReadTeamAgenda)
            scope.TeamBoardBilledOnly = !profile.Has(StaffPermissions.TeamAgenda);

        // Narrow action-specific permission: the arrival endpoint fixes the transition server-side.
        // Tenant/workspace and active staff authorization above still apply. A colleague's client
        // can only be received by employees who may see the team agenda; otherwise only their own.
        if (
            permission.Operation == EmployeeOperation.ReceiveClient
            && profile.Has(StaffPermissions.TeamAgenda)
        )
            scope.OwnAgendaOnly = false;
        await next();
    }
}
