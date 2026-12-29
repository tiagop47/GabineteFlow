using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Services;

/// <summary>
///     Session packs shown in the patient portal. The caller resolves the public target and the
///     authenticated owner; this service only projects the packs bound to that owner in that clinic.
/// </summary>
public sealed class PatientPortalPacksService(IOnlineBookingPortalRepository repository, TimeProvider clock)
{
    public Task<IReadOnlyList<PortalSessionPackView>> ListAsync(
        PublicBookingTarget target,
        string ownerId,
        string verifiedEmail,
        CancellationToken ct
    )
    {
        return repository.ListPortalPacksAsync(
            target,
            ownerId,
            verifiedEmail.Trim().ToLowerInvariant(),
            clock.GetUtcNow(),
            ct
        );
    }
}
