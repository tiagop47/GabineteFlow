using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Abstractions;

public interface IOnlineBookingPhotoRepository
{
    Task<bool> PractitionerExistsAsync(Guid clinic, Guid practitioner, CancellationToken ct);
    Task<bool> EquipmentExistsAsync(Guid clinic, Guid equipment, CancellationToken ct);
    Task<OnlineBookingPhoto?> GetAsync(Guid clinic, Guid practitioner, CancellationToken ct);
    Task SaveAsync(OnlineBookingPhoto photo, bool isNew, ClinicContext context, CancellationToken ct);
    Task<OnlineBookingCoverPhoto?> GetCoverAsync(Guid clinic, CancellationToken ct);

    Task SaveCoverAsync(
        OnlineBookingCoverPhoto photo,
        bool isNew,
        ClinicContext context,
        CancellationToken ct
    );
}
