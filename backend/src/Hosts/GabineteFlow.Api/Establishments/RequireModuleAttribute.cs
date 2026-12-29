using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Commercial;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace GabineteFlow.Api.Establishments;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class RequireModuleAttribute(string module) : Attribute, IAsyncActionFilter
{
    public string Module => module;

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var tenant = context.HttpContext.Features.Get<EstablishmentExecutionContext>();
        if (tenant is not null && !ModuleCatalog.IsLicensed(tenant.ActiveModules, module))
        {
            context.Result = new ObjectResult(
                new ProblemDetails
                {
                    Status = StatusCodes.Status403Forbidden,
                    Title = $"Módulo '{module}' não subscrito.",
                    Detail = $"O módulo '{module}' não se encontra ativo na subscrição desta organização.",
                    Extensions = { ["code"] = "ModuleNotLicensed", ["module"] = module },
                }
            )
            {
                StatusCode = StatusCodes.Status403Forbidden,
            };
            return;
        }

        await next();
    }
}
