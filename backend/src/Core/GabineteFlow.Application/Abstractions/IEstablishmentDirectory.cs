using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

/// <summary>Workspaces of the installed company to which a user has active access.</summary>
public interface IEstablishmentDirectory
{
    Task<IReadOnlyList<EstablishmentChoice>> ListAsync(string userId, CancellationToken ct);
}
