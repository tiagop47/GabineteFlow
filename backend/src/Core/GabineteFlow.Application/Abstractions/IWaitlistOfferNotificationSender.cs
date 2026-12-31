namespace GabineteFlow.Application.Abstractions;

public interface IWaitlistOfferNotificationSender
{
    Task<bool> SendOfferEmailAsync(WaitlistOfferEmailNotification notification, CancellationToken ct);
}

public sealed record WaitlistOfferEmailNotification(
    Guid OrganizationId,
    Guid ClinicId,
    Guid PatientId,
    string ClinicName,
    string RecipientEmail,
    string ServiceName,
    string PractitionerName,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string TimeZone,
    DateTimeOffset ExpiresAtUtc,
    string Token
);
