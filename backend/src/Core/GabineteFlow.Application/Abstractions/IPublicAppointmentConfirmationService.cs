using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

public interface IPublicAppointmentConfirmationService
{
    Task<PublicAppointmentConfirmationView> GetAsync(string token, CancellationToken ct);

    Task<PublicAppointmentConfirmationActionResult> ConfirmAsync(
        string token,
        string? idempotencyKey,
        CancellationToken ct
    );

    Task<PublicAppointmentConfirmationActionResult> RequestRescheduleAsync(
        string token,
        string? note,
        string? idempotencyKey,
        CancellationToken ct
    );
}
