using System.Net.Mail;
using System.Security.Claims;
using System.Security.Cryptography;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Communications;
using Microsoft.AspNetCore.WebUtilities;

namespace GabineteFlow.Api.PatientPortal;

public enum PortalLinkRequestOutcome
{
    Accepted,
    InvalidInput,
    Unavailable,
}

/// <summary>Encapsulates patient-portal magic-link validation, token generation, delivery, and claim construction.</summary>
public sealed class PatientPortalMagicLinkService(
    IPatientPortalIdentity identity,
    IPatientPortalLinkDelivery delivery,
    IConfiguration configuration
)
{
    public async Task<PortalLinkRequestOutcome> RequestLinkAsync(
        PublicBookingTarget target,
        string slug,
        string? rawEmail,
        string? bookingResume,
        CancellationToken ct
    )
    {
        var email = rawEmail?.Trim();
        if (
            email is not { Length: > 0 and <= 254 }
            || !MailAddress.TryCreate(email, out var address)
            || !string.Equals(address.Address, email, StringComparison.Ordinal)
        )
        {
            return PortalLinkRequestOutcome.InvalidInput;
        }

        if (
            !string.IsNullOrEmpty(bookingResume)
            && (
                bookingResume.Length > 320
                || !bookingResume.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            )
        )
        {
            return PortalLinkRequestOutcome.InvalidInput;
        }

        if (
            !delivery.IsReady(target.OrganizationId)
            || !Uri.TryCreate(configuration["PatientPortal:PublicOrigin"], UriKind.Absolute, out var origin)
            || origin.Scheme != Uri.UriSchemeHttps
            || origin.PathAndQuery != "/"
            || origin.UserInfo.Length != 0
            || origin.Fragment.Length != 0
        )
        {
            return PortalLinkRequestOutcome.Unavailable;
        }

        var hashKey = configuration["Communications:RecipientHashKey"];
        if (string.IsNullOrWhiteSpace(hashKey) || hashKey.Length < 32)
        {
            return PortalLinkRequestOutcome.Unavailable;
        }

        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var fragment = $"link={token}";
        if (!string.IsNullOrEmpty(bookingResume))
        {
            fragment += $"&resume={bookingResume}";
        }

        var link = new UriBuilder(new Uri(origin, $"/marcar/{slug.Trim().ToLowerInvariant()}/conta"))
        {
            Fragment = fragment,
        }.Uri;

        if (
            await identity.IssueLinkAsync(target.ClinicId, email, token, ct)
            && !await delivery.SendAsync(target.OrganizationId, email, link, ct, target.ClinicName)
        )
        {
            return PortalLinkRequestOutcome.Unavailable;
        }

        return PortalLinkRequestOutcome.Accepted;
    }

    public async Task<ClaimsPrincipal?> RedeemAsync(
        PublicBookingTarget target,
        string? rawToken,
        CancellationToken ct
    )
    {
        if (
            rawToken is not { Length: 43 } token
            || !token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
        )
        {
            return null;
        }

        var credential = await identity.RedeemLinkAsync(target.ClinicId, token, ct);
        if (credential is null)
        {
            return null;
        }

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, credential.UserId),
            new(ClaimTypes.Role, IPatientPortalIdentity.Role),
            new(PatientPortalSession.Stamp, credential.SecurityStamp),
            new(PatientPortalSession.Clinic, target.ClinicId.ToString()),
        };
        // The redeemed mailbox stays inside the protected cookie, separate from the generated username.
        if (!string.IsNullOrEmpty(credential.VerifiedEmail))
        {
            claims.Add(new Claim(PatientPortalSession.VerifiedEmail, credential.VerifiedEmail));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, PatientPortalSession.Scheme));
    }
}
