using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

public interface IPublicWaitlistOfferService
{
    Task<PublicWaitlistOfferView> GetAsync(string token, CancellationToken ct);

    Task<PublicWaitlistOfferActionResult> ClaimAsync(
        string token,
        string? idempotencyKey,
        CancellationToken ct
    );

    Task<PublicWaitlistOfferActionResult> DeclineAsync(
        string token,
        bool removeFromWaitlist,
        string? idempotencyKey,
        CancellationToken ct
    );
}
