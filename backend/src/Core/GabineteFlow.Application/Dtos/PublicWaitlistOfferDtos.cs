namespace GabineteFlow.Application.Dtos;

public sealed record PublicWaitlistOfferView(
    string ClinicName,
    string ServiceName,
    string PractitionerName,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string TimeZone,
    string Status,
    DateTimeOffset ExpiresAt,
    bool SlotAvailable,
    bool CanClaim,
    bool CanDecline,
    bool WaitlistEntryRemoved
);

public sealed record PublicWaitlistOfferActionResponse(PublicWaitlistOfferView Offer, bool AlreadyApplied);

public sealed record PublicWaitlistOfferActionResult(
    PublicWaitlistOfferActionResponse Response,
    bool IdempotencyReplayed
);

public sealed record DeclineWaitlistOfferRequest(bool RemoveFromWaitlist = false);
