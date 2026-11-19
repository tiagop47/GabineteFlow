using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Abstractions;

public interface IOnlineBookingRepository
{
    /// <summary>Public address lookup. The caller must run it with system data access: no tenant is known yet.</summary>
    Task<PublicBookingTarget?> FindEnabledBySlugAsync(string slug, CancellationToken ct);

    Task<OnlineBookingSettings?> GetSettingsAsync(Guid clinic, CancellationToken ct);

    /// <summary>Reads the enabled homepage and its publication data from a single snapshot of this address.</summary>
    Task<PublicHomeContent?> GetEnabledHomeAsync(Guid clinic, string slug, CancellationToken ct);

    /// <summary>Saves new or changed settings; a slug already used by another clinic is a conflict.</summary>
    Task SaveSettingsAsync(
        OnlineBookingSettings settings,
        bool isNew,
        ClinicContext context,
        CancellationToken ct
    );

    Task<(string Name, string TimeZone)> GetClinicAsync(Guid clinic, CancellationToken ct);

    Task<IReadOnlyList<PublicService>> ListServicesAsync(
        Guid clinic,
        IReadOnlyList<Guid> ids,
        CancellationToken ct
    );

    Task<PublicProfile?> GetProfileAsync(Guid clinic, CancellationToken ct);

    /// <summary>Saves the homepage content; a concurrent first save or a stale version is a stale-version error.</summary>
    Task SaveProfileAsync(PublicProfile profile, bool isNew, ClinicContext context, CancellationToken ct);

    /// <summary>Active practitioners with a configured working schedule; others are never offered online.</summary>
    Task<IReadOnlyList<PublicPractitioner>> ListBookablePractitionersAsync(Guid clinic, CancellationToken ct);

    /// <summary>Serializes submissions and replays a stable receipt before checking mutable booking state.</summary>
    Task<OnlineBookingReceipt> ExecuteRequestAsync(
        Guid clinic,
        string key,
        string hash,
        DateTimeOffset now,
        Func<Task<OnlineBookingReceipt>> submit,
        CancellationToken ct
    );

    /// <summary>Creates a separate unverified patient; never associates a public request by name/phone alone.</summary>
    Task<Guid> CreateUnverifiedPatientAsync(
        Guid clinic,
        string name,
        string phone,
        string? email,
        DateTimeOffset now,
        CancellationToken ct
    );

    /// <summary>Deactivates a patient created by a request that could not be booked (no physical delete).</summary>
    Task DeactivatePatientAsync(Guid patient, CancellationToken ct);

    Task<Guid?> GetPendingPatientAsync(
        Guid clinic,
        Guid appointment,
        DateTimeOffset now,
        CancellationToken ct
    );

    /// <summary>Deactivates the unverified record left behind, unless something else already uses it.</summary>
    Task RetireUnverifiedPatientAsync(
        ClinicContext context,
        Guid patient,
        DateTimeOffset now,
        CancellationToken ct
    );

    Task<IReadOnlyList<PendingOnlineRequest>> ListPendingAsync(
        Guid clinic,
        DateTimeOffset now,
        CancellationToken ct
    );

    Task<int> CountPendingByPhoneAsync(Guid clinic, string phone, DateTimeOffset now, CancellationToken ct);

    Task<PortalBookingRequests> ListPortalRequestsAsync(
        PublicBookingTarget target,
        string ownerId,
        int page,
        DateTimeOffset now,
        CancellationToken ct
    );
}
