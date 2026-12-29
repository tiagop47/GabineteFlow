namespace GabineteFlow.Application.Abstractions;

/// <summary>
///     Operational scope of the public store chooser: the single installation company and its
///     active establishments. Resolved with system access; null while the installation is not provisioned.
/// </summary>
public sealed record PublicStoreScope(
    Guid OrganizationId,
    IReadOnlyList<Guid> ClinicIds,
    string? OrganizationName = null
);

public interface IPublicStoreDirectory
{
    Task<PublicStoreScope?> GetScopeAsync(CancellationToken ct);

    /// <summary>
    ///     False only when an establishment record exists and is suspended; standalone clinics
    ///     without one cannot be suspended. A failed read throws — callers must never fail open.
    /// </summary>
    Task<bool> IsActiveAsync(Guid establishmentId, CancellationToken ct);
}
