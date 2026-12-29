using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

internal static class EquipmentBooking
{
    // The caller holds the equipment lock through the write.
    public static async Task<int> GetCleanupMinutesAsync(
        ApplicationDbContext db,
        Guid clinic,
        Guid? equipment,
        CancellationToken ct
    )
    {
        if (!equipment.HasValue)
        {
            return 0;
        }

        var state = await db
            .Equipment.AsNoTracking()
            .Where(x => x.ClinicId == clinic && x.Id == equipment)
            .Select(x => new
            {
                x.Active,
                x.InMaintenance,
                x.CleanupMinutes,
            })
            .SingleOrDefaultAsync(ct);
        if (state is null || !state.Active)
        {
            throw new ConflictException(
                "A máquina deste serviço está desativada. Escolha outro horário ou serviço."
            );
        }

        if (state.InMaintenance)
        {
            throw new ConflictException(
                "Este equipamento encontra-se em manutenção e não aceita novas marcações."
            );
        }

        return state.CleanupMinutes;
    }
}
