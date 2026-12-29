using System.Security.Cryptography;
using System.Text;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Signing;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Services;

/// <summary>Shared primitives for tablet document signing services.</summary>
internal static class DocumentSigningSupport
{
    public const string SessionUnlocked = "SigningSession.Unlocked";
    public const string SessionAbandoned = "SigningSession.Abandoned";
    public const string Core = "Core";
    public static readonly TimeSpan RequestLifetime = TimeSpan.FromMinutes(30);

    public static readonly PasswordHasher<StaffPinCredential> PinHasher = new();

    public static string SecretHash(string secret)
    {
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(secret)));
    }

    public static SigningSessionException Session401()
    {
        return new SigningSessionException(401, "SigningSessionInvalid");
    }

    public static SigningSessionException Session410()
    {
        return new SigningSessionException(410, "SigningRequestExpired");
    }

    public static UnauthorizedAccessException PinRefused()
    {
        return new UnauthorizedAccessException("PIN inválido ou bloqueado.");
    }

    public static Task<string> ClinicNameAsync(ApplicationDbContext db, Guid clinicId, CancellationToken ct)
    {
        return db.Clinics.AsNoTracking().Where(x => x.Id == clinicId).Select(x => x.Name).SingleAsync(ct);
    }

    public static async Task EnsureExitPinAvailableAsync(
        ApplicationDbContext db,
        IEstablishmentAccessService access,
        Guid organizationId,
        Guid clinicId,
        Guid witnessStaffMemberId,
        Guid? issuerStaffMemberId,
        CancellationToken ct
    )
    {
        if (await HasUsableExitPinAsync(db, access, organizationId, clinicId, witnessStaffMemberId, ct))
        {
            return;
        }

        if (
            issuerStaffMemberId.HasValue
            && issuerStaffMemberId.Value != witnessStaffMemberId
            && await HasUsableExitPinAsync(
                db,
                access,
                organizationId,
                clinicId,
                issuerStaffMemberId.Value,
                ct
            )
        )
        {
            return;
        }

        throw new ConflictException(
            "Defina um PIN de assinatura antes de iniciar o modo assinatura no tablet.",
            "SigningPinRequired"
        );
    }

    public static async Task<bool> HasUsableExitPinAsync(
        ApplicationDbContext db,
        IEstablishmentAccessService access,
        Guid organizationId,
        Guid clinicId,
        Guid staffMemberId,
        CancellationToken ct
    )
    {
        var staff = await db
            .StaffMembers.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.Id == staffMemberId && x.Active)
            .Select(x => new { x.UserId })
            .SingleOrDefaultAsync(ct);
        if (staff is null)
        {
            return false;
        }

        var staffAccess = await access.ResolveContextAsync(staff.UserId, clinicId, ct);
        if (
            staffAccess.Status != EstablishmentAccessStatus.Authorized
            || staffAccess.Context is not { } context
            || context.EstablishmentId != clinicId
            || !SigningPolicy.CanUsePin(context)
        )
        {
            return false;
        }

        var credential = await db
            .StaffPinCredentials.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.StaffMemberId == staffMemberId)
            .SingleOrDefaultAsync(ct);
        return credential is not null;
    }

    public static SignedDocumentCopy Copy(SignedDocument x, string clinicName)
    {
        return new SignedDocumentCopy(
            1,
            x.Id,
            x.SigningRequestId,
            x.Kind,
            x.TemplateKey,
            x.TemplateRevision,
            x.RendererVersion,
            x.DocumentTitle,
            x.DocumentText,
            x.DocumentSha256,
            SigningDocumentRenderer.ParseChoices(x.OptionsJson),
            x.SignerName,
            x.StrokeFormatVersion,
            SignatureStrokes.FromJson(x.StrokesJson),
            x.SignedAtUtc,
            x.WitnessStaffMemberId,
            x.ClinicId,
            clinicName
        );
    }

    /// <summary>Staff identity resolved for the witness of a request or for the PIN exit.</summary>
    public sealed record StaffRef(Guid Id, string UserId);
}
