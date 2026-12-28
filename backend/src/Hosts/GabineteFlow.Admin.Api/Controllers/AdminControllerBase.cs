using System.Security.Claims;
using GabineteFlow.Admin.Core.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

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
