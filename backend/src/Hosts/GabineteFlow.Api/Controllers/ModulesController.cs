using GabineteFlow.Api.Team;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Commercial;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/modules")]
[Authorize(Policy = "Clinic")]
public sealed class ModulesController : ControllerBase
{
    [HttpGet]
    [EmployeeAccess(EmployeeOperation.Session)]
    public ActionResult<IReadOnlyList<ModuleLicenseView>> List()
    {
        var tenant = HttpContext.Features.Get<EstablishmentExecutionContext>();
        Response.Headers.CacheControl = "no-store";
        return Ok(
            ModuleCatalog
                .All.Select(m => new ModuleLicenseView(
                    m.Code,
                    m.Name,
                    m.Dependencies,
                    tenant is null || ModuleCatalog.IsLicensed(tenant.ActiveModules, m.Code)
                ))
                .ToArray()
        );
    }
}
