using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Admin.Core.Persistence;

public static class AdminSchemaGuard
{
    public static async Task EnsureOperationalSchemaReadyAsync(
        AdminDbContext adminDb,
        CancellationToken ct = default
    )
    {
        var operationalSchemaReady = await adminDb
            .Database.SqlQueryRaw<bool>(
                """
                SELECT EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'public' AND table_name = 'Clinics' AND column_name = 'Version'
                ) AS "Value"
                """
            )
            .SingleAsync(ct);
        if (!operationalSchemaReady)
        {
            throw new InvalidOperationException(
                "Aplique primeiro as migrações da aplicação (Infrastructure). O Admin escreve em Clinics.Version."
            );
        }
    }
}
