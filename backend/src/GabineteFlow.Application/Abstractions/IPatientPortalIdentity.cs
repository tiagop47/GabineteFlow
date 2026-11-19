namespace GabineteFlow.Application.Abstractions;

public sealed record PatientPortalCredential(string UserId, string SecurityStamp);

public interface IPatientPortalIdentity
{
    const string Role = "Patient";
    Task<bool> IssueLinkAsync(Guid clinicId, string email, string token, CancellationToken ct);
    Task<PatientPortalCredential?> RedeemLinkAsync(Guid clinicId, string token, CancellationToken ct);
    Task<bool> IsCurrentAsync(Guid clinicId, string userId, string securityStamp);
}
