using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Services;

/// <summary>Session pack templates, patient packs and pack-billed appointment settlement. Clinic-scoped.</summary>
public sealed class SessionPacksApplicationService(ISessionPacksRepository packs)
{
    public Task<IReadOnlyList<SessionPackTemplateView>> ListTemplatesAsync(Guid clinic, CancellationToken ct)
    {
        return packs.ListTemplatesAsync(clinic, ct);
    }

    public Task<SessionPackTemplateView> AddTemplateAsync(
        ClinicContext context,
        SaveSessionPackTemplate request,
        CancellationToken ct
    )
    {
        return packs.AddTemplateAsync(context, request, ct);
    }

    public Task<SessionPackTemplateView> UpdateTemplateAsync(
        ClinicContext context,
        Guid id,
        UpdateSessionPackTemplate request,
        CancellationToken ct
    )
    {
        return packs.UpdateTemplateAsync(context, id, request, ct);
    }

    public Task<IReadOnlyList<PatientSessionPackView>> ListPatientPacksAsync(
        Guid clinic,
        Guid patientId,
        CancellationToken ct
    )
    {
        return packs.ListPatientPacksAsync(clinic, patientId, ct);
    }

    public Task<IReadOnlyList<PatientSessionPackView>> ListPatientPacksForClinicsAsync(
        IReadOnlyCollection<Guid> clinicIds,
        Guid patientId,
        CancellationToken ct
    )
    {
        return packs.ListPatientPacksForClinicsAsync(clinicIds, patientId, ct);
    }

    public Task<PatientSessionPackView> AdjustPackAsync(
        ClinicContext context,
        Guid packId,
        AdjustSessionPack request,
        CancellationToken ct
    )
    {
        return packs.AdjustPackAsync(context, packId, request, ct);
    }

    public Task<SettleWithPackResponse> SettleAppointmentWithPackAsync(
        ClinicContext context,
        Guid appointmentId,
        Guid? packId,
        string? idempotencyKey,
        CancellationToken ct
    )
    {
        return packs.SettleAppointmentWithPackAsync(context, appointmentId, packId, idempotencyKey, ct);
    }
}
