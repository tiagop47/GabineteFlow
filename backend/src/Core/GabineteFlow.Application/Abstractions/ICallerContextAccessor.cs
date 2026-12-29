using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

/// <summary>
///     Host-neutral accessor for the active caller's execution context and role capabilities,
///     keeping persistence repositories and infrastructure services independent of ASP.NET Core HttpContext.
/// </summary>
public interface ICallerContextAccessor
{
    EstablishmentExecutionContext? CurrentTenant { get; }
    bool CanAuthorizeClinicalAccess { get; }
}
