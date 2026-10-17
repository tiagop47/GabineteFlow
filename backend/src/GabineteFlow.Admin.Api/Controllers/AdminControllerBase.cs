using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using GabineteFlow.Admin.Api.Security;

namespace GabineteFlow.Admin.Api.Controllers;

[ApiController]
[Authorize(Policy = PlatformOwnerCredentials.Scheme)]
public abstract class AdminControllerBase : ControllerBase
{
    protected string CurrentActorId
    {
        get
        {
            return User.FindFirstValue(ClaimTypes.NameIdentifier)
                ?? throw new InvalidOperationException("Authenticated platform actor is required.");
        }
    }
}
