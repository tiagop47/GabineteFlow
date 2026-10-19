using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Abstractions;

public interface IOnlineBookingRepository
{
    /// <summary>Public address lookup. The caller must run it with system data access: no tenant is known yet.</summary>
    Task<PublicBookingTarget?> FindEnabledBySlugAsync(string slug, CancellationToken ct);

    Task<OnlineBookingSettings?> GetSettingsAsync(Guid clinic, CancellationToken ct);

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

    /// <summary>Active practitioners with a configured working schedule; others are never offered online.</summary>
    Task<IReadOnlyList<PublicPractitioner>> ListBookablePractitionersAsync(Guid clinic, CancellationToken ct);

    /// <summary>Reuses an active patient with the same name and phone in the organization, else creates one.</summary>
    Task<(Guid Id, bool Created)> FindOrCreatePatientAsync(
        Guid clinic,
        string name,
        string phone,
        string? email,
        DateTimeOffset now,
        CancellationToken ct
    );

    /// <summary>Deactivates a patient created by a request that could not be booked (no physical delete).</summary>
    Task DeactivatePatientAsync(Guid patient, CancellationToken ct);

    Task<IReadOnlyList<PendingOnlineRequest>> ListPendingAsync(
        Guid clinic,
        DateTimeOffset now,
        CancellationToken ct
    );

    Task<int> CountPendingByPhoneAsync(Guid clinic, string phone, DateTimeOffset now, CancellationToken ct);
}
