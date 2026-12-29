using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

/// <summary>Session pack templates, patient packs and pack-billed appointment settlement. Clinic-scoped.</summary>
public interface ISessionPacksRepository
{
    Task<IReadOnlyList<SessionPackTemplateView>> ListTemplatesAsync(Guid clinic, CancellationToken ct);

    Task<SessionPackTemplateView> AddTemplateAsync(
        ClinicContext context,
        SaveSessionPackTemplate request,
        CancellationToken ct
    );

    Task<SessionPackTemplateView> UpdateTemplateAsync(
        ClinicContext context,
        Guid id,
        UpdateSessionPackTemplate request,
        CancellationToken ct
    );

    Task<IReadOnlyList<PatientSessionPackView>> ListPatientPacksAsync(
        Guid clinic,
        Guid patientId,
        CancellationToken ct
    );

    /// <summary>Packs and ledger of a patient across every authorized clinic of the organization (GDPR export).</summary>
    Task<IReadOnlyList<PatientSessionPackView>> ListPatientPacksForClinicsAsync(
        IReadOnlyCollection<Guid> clinicIds,
        Guid patientId,
        CancellationToken ct
    );

    Task<PatientSessionPackView> AdjustPackAsync(
        ClinicContext context,
        Guid packId,
        AdjustSessionPack request,
        CancellationToken ct
    );

    /// <summary>
    ///     Settles one appointment with a session pack. The Idempotency-Key replays the stored result for the
    ///     same appointment and conflicts for any other use.
    /// </summary>
    Task<SettleWithPackResponse> SettleAppointmentWithPackAsync(
        ClinicContext context,
        Guid appointmentId,
        Guid? packId,
        string? idempotencyKey,
        CancellationToken ct
    );
}
