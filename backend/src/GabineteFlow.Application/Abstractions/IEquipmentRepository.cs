using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

public interface IEquipmentRepository
{
    Task<IReadOnlyList<EquipmentView>> ListAsync(Guid clinic, CancellationToken ct);

    Task<EquipmentView> CreateAsync(ClinicContext context, CreateEquipment request, CancellationToken ct);

    Task<EquipmentView> UpdateAsync(
        ClinicContext context,
        Guid id,
        UpdateEquipment request,
        CancellationToken ct
    );

    Task<IReadOnlyList<EquipmentUtilizationItem>> GetUtilizationAsync(
        Guid clinicId,
        DateOnly fromDate,
        DateOnly toDate,
        DateTimeOffset periodStartUtc,
        DateTimeOffset periodEndUtc,
        DateTimeOffset nowUtc,
        IReadOnlyList<Guid>? publicEquipmentIds,
        CancellationToken ct
    );

    /// <summary>Machines of one clinic with their sessions overlapping [fromUtc, toUtc); null id lists all.
    /// Unknown or foreign ids throw NotFound.</summary>
    Task<EquipmentBoardData> GetBoardAsync(
        Guid clinicId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        Guid? equipmentId,
        CancellationToken ct
    );
}
