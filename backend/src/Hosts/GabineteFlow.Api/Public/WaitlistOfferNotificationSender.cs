using GabineteFlow.Application.Abstractions;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Security;

namespace GabineteFlow.Api.Public;

internal sealed class WaitlistOfferNotificationSender(
    IWaitlistOfferEmailDelivery delivery,
    AppointmentConfirmationOptions options
) : IWaitlistOfferNotificationSender
{
    public Task<bool> SendOfferEmailAsync(WaitlistOfferEmailNotification notification, CancellationToken ct)
    {
        if (options.PublicOrigin is not { } origin)
            return Task.FromResult(false);

        return delivery.SendAsync(
            new WaitlistOfferEmailRequest(
                notification.OrganizationId,
                notification.ClinicId,
                notification.PatientId,
                notification.ClinicName,
                notification.RecipientEmail,
                notification.ServiceName,
                notification.PractitionerName,
                notification.StartsAt,
                notification.EndsAt,
                notification.TimeZone,
                notification.ExpiresAtUtc,
                new Uri(origin, $"/vaga/{notification.Token}")
            ),
            ct
        );
    }
}
