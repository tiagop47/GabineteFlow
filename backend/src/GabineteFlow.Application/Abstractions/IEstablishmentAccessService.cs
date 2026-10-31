using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

/// <summary>Revalidates a user's access, role and licensed modules in a workspace of this installation.</summary>
public interface IEstablishmentAccessService
{
    Task<EstablishmentAccessResult> ResolveContextAsync(
        string userId,
        Guid? establishmentId,
        CancellationToken ct
    );
}
