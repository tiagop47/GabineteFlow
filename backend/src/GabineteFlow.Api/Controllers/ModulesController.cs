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
    public IActionResult List()
    {
        var tenant = HttpContext.Features.Get<EstablishmentExecutionContext>();
        Response.Headers.CacheControl = "no-store";
        return Ok(
            ModuleCatalog.All.Select(m => new
            {
                m.Code,
                m.Name,
                m.Dependencies,
                Licensed = tenant is null || ModuleCatalog.IsLicensed(tenant.ActiveModules, m.Code),
            })
        );
    }
}
