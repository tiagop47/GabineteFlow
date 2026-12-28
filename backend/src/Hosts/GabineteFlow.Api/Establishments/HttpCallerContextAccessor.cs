using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Api.Establishments;

internal sealed class HttpCallerContextAccessor(IHttpContextAccessor http) : ICallerContextAccessor
{
    public EstablishmentExecutionContext? CurrentTenant =>
        http.HttpContext?.Features.Get<EstablishmentExecutionContext>();

    public bool CanAuthorizeClinicalAccess =>
        http.HttpContext?.User.IsInRole("Admin") == true
        || http.HttpContext?.User.IsInRole("Reception") == true;
}
