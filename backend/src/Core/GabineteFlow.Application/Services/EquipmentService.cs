using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Services;

/// <summary>Machines of a clinic; persistence enforces names, versions and the booking locks.</summary>
public sealed class EquipmentService(IEquipmentRepository store)
{
    public Task<IReadOnlyList<EquipmentView>> ListAsync(Guid clinic, CancellationToken ct)
    {
        return store.ListAsync(clinic, ct);
    }

    public Task<EquipmentView> CreateAsync(
        ClinicContext context,
        CreateEquipment request,
        CancellationToken ct
    )
    {
        return store.CreateAsync(context, request, ct);
    }

    public Task<EquipmentView> UpdateAsync(
        ClinicContext context,
        Guid id,
        UpdateEquipment request,
        CancellationToken ct
    )
    {
        return store.UpdateAsync(context, id, request, ct);
    }
}
