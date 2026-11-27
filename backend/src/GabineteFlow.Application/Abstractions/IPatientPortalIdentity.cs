namespace GabineteFlow.Application.Abstractions;

/// <summary>The verified mailbox comes from the redeemed link only; it is never read from the account row.</summary>
public sealed record PatientPortalCredential(
    string UserId,
    string SecurityStamp,
    string? VerifiedEmail = null
);

public interface IPatientPortalIdentity
{
    const string Role = "Patient";
    Task<bool> IssueLinkAsync(Guid clinicId, string email, string token, CancellationToken ct);
    Task<PatientPortalCredential?> RedeemLinkAsync(Guid clinicId, string token, CancellationToken ct);
    Task<bool> IsCurrentAsync(Guid clinicId, string userId, string securityStamp);
}
