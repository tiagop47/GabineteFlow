using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

/// <summary>Rules for XD customer references that both patient creation and XD linking must apply.</summary>
internal static class XdCustomerReferenceGuard
{
    public const string ErasedXdCustomerMessage =
        "Os dados deste cliente XD foram anonimizados a pedido do titular e não podem ser importados.";

    public static Task<ExternalCustomerReference?> FindAsync(
        ApplicationDbContext db,
        ClinicOrganizationScope scope,
        Guid clinic,
        Guid patient,
        CancellationToken ct
    )
    {
        return db
            .CustomerReferences.AsNoTracking()
            .SingleOrDefaultAsync(
                x =>
                    x.ClinicId == clinic
                    && x.PatientId == patient
                    && scope.Organizations(clinic).Contains(EF.Property<Guid>(x, "OrganizationId")),
                ct
            );
    }

    public static async Task EnsureNoCollisionAsync(
        ApplicationDbContext db,
        ExternalCustomerReference reference,
        CancellationToken ct
    )
    {
        var normalizedKey = reference.CustomerKey.ToLowerInvariant();
        if (
            await db.CustomerReferences.AnyAsync(
                x =>
                    x.ClinicId == reference.ClinicId
                    && x.ConnectionId == reference.ConnectionId
                    && x.CustomerId == reference.CustomerId,
                ct
            )
        )
        {
            throw new ConflictException("Este cliente XD já está associado a uma ficha neste gabinete.");
        }

        if (
            await db
                .CustomerReferences.Where(x =>
                    x.ClinicId == reference.ClinicId && x.ConnectionId == reference.ConnectionId
                )
                .Select(x => x.CustomerKey.ToLower())
                .AnyAsync(k => k == normalizedKey, ct)
        )
        {
            throw new ConflictException(
                "Já existe uma ficha associada à mesma chave de cliente XD neste gabinete."
            );
        }

        if (
            await db.CustomerReferences.AnyAsync(
                x => x.ClinicId == reference.ClinicId && x.PatientId == reference.PatientId,
                ct
            )
        )
        {
            throw new ConflictException("O cliente já tem uma ligação XD. A substituição exige revisão.");
        }
    }
}
