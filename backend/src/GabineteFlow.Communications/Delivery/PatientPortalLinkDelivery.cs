using Microsoft.Extensions.Configuration;

namespace GabineteFlow.Communications;

public interface IPatientPortalLinkDelivery
{
    bool IsReady { get; }
    Task<bool> SendAsync(Guid organizationId, string email, Uri link, CancellationToken ct);
}

internal sealed class PatientPortalLinkDelivery(
    IDeliveryGate gate,
    ISendSafeguards safeguards,
    IEmailGateway gateway,
    IConfiguration configuration
) : IPatientPortalLinkDelivery
{
    public bool IsReady =>
        bool.TryParse(configuration["PatientPortal:MailgunTrackingDisabled"], out var disabled)
        && disabled
        && gate.ChannelReady("email");

    public async Task<bool> SendAsync(Guid organizationId, string email, Uri link, CancellationToken ct)
    {
        const string channel = "email";
        if (!IsReady)
            return false;
        if (!safeguards.RecipientAllowed(channel, email))
            return true;

        var id = Guid.NewGuid();
        if (
            await safeguards.BlockedUntilAsync(channel, ct) is not null
            || !await safeguards.TryConsumeQuotaAsync(organizationId, id, channel, 1, ct)
        )
            return false;

        var result = await gateway.SendAsync(
            new(
                id,
                email,
                null,
                "O teu link de acesso",
                $"Para entrar, abre este link:\n{link.AbsoluteUri}\n\nO link expira em 15 minutos e só pode ser usado uma vez. Se não o pediste, ignora este email.",
                "GabineteFlow"
            ),
            ct
        );
        if (result.Outcome is DeliveryOutcome.Rejected or DeliveryOutcome.NotAttempted)
            await safeguards.ReleaseAsync(organizationId, id, channel, 1, ct);
        await safeguards.RecordOutcomeAsync(channel, result.Outcome, ct);
        return result.Outcome is DeliveryOutcome.Accepted or DeliveryOutcome.Unknown;
    }
}
