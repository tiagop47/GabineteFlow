using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Security;
using GabineteFlow.Scheduling.SmartScheduling;

namespace GabineteFlow.Application.Abstractions;

public sealed record PublicWaitlistOfferTarget(
    WaitlistOfferDetails Details,
    string EntryStatus,
    bool SlotAvailable,
    WaitlistOfferAppointmentSnapshot? Appointment
);

public sealed record WaitlistOfferAppointmentSnapshot(
    AppointmentStatus Status,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    Guid PractitionerId
);

public sealed record WaitlistOfferRequestKey(string ActorId, string Key, string RequestHash);

public sealed record WaitlistOfferDecision(
    PublicWaitlistOfferTarget Target,
    bool AlreadyApplied,
    bool IdempotencyReplayed
);

public interface IPublicWaitlistOfferRepository
{
    Task<PublicWaitlistOfferTarget> GetAsync(WaitlistOfferTokenPayload payload, CancellationToken ct);

    /// <summary>Schedule under the offer and entry locks in the same transaction as confirmation.</summary>
    Task<WaitlistOfferDecision> ClaimAsync(
        WaitlistOfferTokenPayload payload,
        WaitlistOfferRequestKey? request,
        Func<WaitlistOffer, WaitlistEntry, CancellationToken, Task<CreatedAppointment>> schedule,
        CancellationToken ct
    );

    Task<WaitlistOfferDecision> DeclineAsync(
        WaitlistOfferTokenPayload payload,
        bool removeFromWaitlist,
        WaitlistOfferRequestKey? request,
        CancellationToken ct
    );
}
