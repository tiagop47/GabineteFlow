using System.Security.Cryptography;
using System.Text;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Signing;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.AspNetCore.Identity;

namespace GabineteFlow.Infrastructure.Services;

/// <summary>Slice A of tablet signatures: RGPD/marketing consent. Every query filters explicitly by workspace
/// (ClinicId) or organization. Mutations on a request take the patient advisory lock first (global order in
/// <see cref="AvailabilityRepository"/>) and then the request row FOR UPDATE.</summary>
public sealed partial class DocumentSigningService(
    ApplicationDbContext db,
    IRecipientPreferencesService preferences,
    IEstablishmentAccessService access,
    IOrganizationModules modules,
    TimeProvider clock
) : IDocumentSigningService
{
    public static readonly TimeSpan RequestLifetime = TimeSpan.FromMinutes(30);

    /// <summary>The cookie outlives the request so the copy and the PIN exit still work after signing/expiry.</summary>
    public static readonly TimeSpan CookieGrace = TimeSpan.FromMinutes(30);

    private const string Core = "Core";
    private static readonly PasswordHasher<StaffPinCredential> PinHasher = new();

    /// <summary>Staff identity resolved for the witness of a request or for the PIN exit.</summary>
    private sealed record StaffRef(Guid Id, string UserId);

    private static void RequireLeader(EstablishmentExecutionContext tenant)
    {
        if (tenant.OrganizationRole != "Leader")
            throw new UnauthorizedAccessException(
                "Só o líder pode consultar ou alterar documentos assinados."
            );
    }

    private static void RequireIssuer(EstablishmentExecutionContext tenant)
    {
        if (tenant.UserRole is not ("Admin" or "Reception") && tenant.OrganizationRole != "Leader")
            throw new UnauthorizedAccessException("Sem permissão para recolher assinaturas.");
    }

    private static string SecretHash(string secret) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(secret)));

    private static SigningSessionException Session401() => new(401, "SigningSessionInvalid");

    private static SigningSessionException Session410() => new(410, "SigningRequestExpired");

    private static UnauthorizedAccessException PinRefused() => new("PIN inválido ou bloqueado.");
}
