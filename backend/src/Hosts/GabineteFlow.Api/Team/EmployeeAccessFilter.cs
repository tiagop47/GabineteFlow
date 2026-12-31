using System.Security.Claims;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.AspNetCore.Authorization;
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
        if (IsAnonymous(action))
        {
            await next();
            return;
        }

        var user = action.HttpContext.User;
        if (!AppliesToEmployee(user))
        {
            await next();
            return;
        }

        scope.OwnAgendaOnly = true;
        var permission = EmployeePermissionOf(action);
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

        var profile = await ResolveProfileAsync(action, user);
        scope.PractitionerId = profile?.PractitionerId;
        scope.StaffMemberId = profile?.StaffMemberId;
        if (profile is null)
        {
            action.Result = StaffProfileRequired();
            return;
        }

        if (!OperationAllowed(permission.Operation, action.HttpContext.Request, profile))
        {
            action.Result = new ForbidResult();
            return;
        }

        var denial = OwnScopeDenial(action, permission.Operation);
        if (denial is not null)
        {
            action.Result = denial;
            return;
        }

        ApplyScopeFlags(permission.Operation, profile);
        await next();
    }

    private static bool IsAnonymous(ActionExecutingContext action)
    {
        if (action.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any())
        {
            return true;
        }

        return action.ActionDescriptor is ControllerActionDescriptor controllerAction
            && (
                controllerAction.MethodInfo.GetCustomAttributes(inherit: true).OfType<IAllowAnonymous>().Any()
                || controllerAction
                    .ControllerTypeInfo.GetCustomAttributes(inherit: true)
                    .OfType<IAllowAnonymous>()
                    .Any()
            );
    }

    private static bool AppliesToEmployee(ClaimsPrincipal user)
    {
        return user.IsInRole("Practitioner") && !user.IsInRole("Admin") && !user.IsInRole("Reception");
    }

    private static EmployeeAccessAttribute? EmployeePermissionOf(ActionExecutingContext action)
    {
        return ((ControllerActionDescriptor)action.ActionDescriptor)
            .MethodInfo.GetCustomAttributes(typeof(EmployeeAccessAttribute), false)
            .Cast<EmployeeAccessAttribute>()
            .SingleOrDefault();
    }

    private async Task<ActiveStaffProfile?> ResolveProfileAsync(
        ActionExecutingContext action,
        ClaimsPrincipal user
    )
    {
        return await profiles.ResolveAsync(
            user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "",
            context.ClinicId,
            action.HttpContext.Features.Get<EstablishmentExecutionContext>()?.OrganizationId,
            action.HttpContext.RequestAborted
        );
    }

    private static ObjectResult StaffProfileRequired()
    {
        return new ObjectResult(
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
    }

    private static bool OperationAllowed(
        EmployeeOperation operation,
        HttpRequest request,
        ActiveStaffProfile profile
    )
    {
        var read = HttpMethods.IsGet(request.Method);
        var post = HttpMethods.IsPost(request.Method);
        var put = HttpMethods.IsPut(request.Method);
        return operation switch
        {
            EmployeeOperation.Read or EmployeeOperation.ReadOwnAvailability => read,
            EmployeeOperation.ReadTeamAgenda => read
                && (
                    profile.Has(StaffPermissions.TeamAgenda) || profile.Has(StaffPermissions.TeamAgendaBilled)
                ),
            EmployeeOperation.ScheduleOwn or EmployeeOperation.ManageOwn or EmployeeOperation.ReceiveClient =>
                post,
            EmployeeOperation.OwnPatientsClinical => read || post || put,
            EmployeeOperation.CreatePatient or EmployeeOperation.SearchPatientOptions => post,
            _ => false,
        };
    }

    private IActionResult? OwnScopeDenial(ActionExecutingContext action, EmployeeOperation operation)
    {
        if (operation == EmployeeOperation.ScheduleOwn)
        {
            action.ActionArguments.TryGetValue("request", out var value);
            var practitionerId = value switch
            {
                ScheduleAppointment single => single.PractitionerId,
                PreviewAppointmentSeriesRequest preview => preview.PractitionerId,
                ScheduleAppointmentSeriesRequest series => series.PractitionerId,
                _ => (Guid?)null,
            };
            if (practitionerId is null || practitionerId != scope.PractitionerId)
            {
                return new ForbidResult();
            }
        }

        if (
            operation == EmployeeOperation.ManageOwn
            && action.ActionArguments.TryGetValue("request", out var manageValue)
            && manageValue is RescheduleAppointment reschedule
            && reschedule.PractitionerId is Guid targetPractitioner
            && targetPractitioner != scope.PractitionerId
        )
        {
            return new ForbidResult();
        }

        if (
            operation == EmployeeOperation.ReadOwnAvailability
            && (
                !action.ActionArguments.TryGetValue("practitionerId", out var id)
                || id is not Guid requested
                || requested != scope.PractitionerId
            )
        )
        {
            return new NotFoundResult();
        }

        return null;
    }

    private void ApplyScopeFlags(EmployeeOperation operation, ActiveStaffProfile profile)
    {
        if (operation == EmployeeOperation.ReadTeamAgenda)
        {
            scope.TeamBoardBilledOnly = !profile.Has(StaffPermissions.TeamAgenda);
        }

        // Narrow action-specific permission: the arrival endpoint fixes the transition server-side.
        // Tenant/workspace and active staff authorization above still apply. A colleague's client
        // can only be received by employees who may see the team agenda; otherwise only their own.
        if (operation == EmployeeOperation.ReceiveClient && profile.Has(StaffPermissions.TeamAgenda))
        {
            scope.OwnAgendaOnly = false;
        }
    }
}
