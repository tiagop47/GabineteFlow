using GabineteFlow.Application.Abstractions;
using GabineteFlow.Communications;

namespace GabineteFlow.Infrastructure.Integrations;

internal sealed class CommunicationHealthReaderAdapter(ICommunicationsService communications)
    : ICommunicationHealthReader
{
    public async Task<CommunicationAttentionCounts> GetAttentionCountsAsync(
        Guid clinicId,
        CancellationToken ct
    )
    {
        var health = await communications.GetHealthAsync(clinicId, ct);
        return new CommunicationAttentionCounts(
            health.FailedLast24Hours,
            health.OverdueMessages,
            health.UnknownMessages
        );
    }
}

internal sealed class PatientContactPreferencesAdapter(IRecipientPreferencesService preferences)
    : IPatientContactPreferencesPort
{
    public async Task<PatientContactPreferencesView> GetAsync(
        Guid organizationId,
        Guid patientId,
        CancellationToken ct
    )
    {
        return Map(await preferences.GetAsync(organizationId, patientId, ct));
    }

    public async Task<PatientContactPreferencesView> UpdateAsync(
        Guid clinicId,
        string actorId,
        Guid organizationId,
        Guid patientId,
        UpdatePatientContactPreferencesRequest request,
        CancellationToken ct
    )
    {
        return Map(
            await preferences.UpdateAsync(
                clinicId,
                actorId,
                organizationId,
                patientId,
                new UpdatePatientCommunicationPreferences(
                    request.TransactionalSmsAllowed,
                    request.TransactionalEmailAllowed,
                    request.PromotionalSmsConsent,
                    request.PromotionalEmailConsent,
                    request.Version,
                    request.BirthdaySmsAllowed
                ),
                ct
            )
        );
    }

    private static PatientContactPreferencesView Map(PatientCommunicationPreferences value)
    {
        return new PatientContactPreferencesView(
            value.TransactionalSmsAllowed,
            value.TransactionalEmailAllowed,
            value.PromotionalSmsConsent,
            value.PromotionalEmailConsent,
            value.UpdatedAt,
            value.UpdatedBy,
            value.Version,
            value.BirthdaySmsAllowed
        );
    }
}
