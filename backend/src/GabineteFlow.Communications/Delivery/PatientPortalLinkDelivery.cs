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
    IConfiguration configuration,
    SmsAccountConfiguration? accountConfiguration = null,
    IEmailAccountSource? accountSource = null
) : IPatientPortalLinkDelivery
{
    // Only the explicit Resend-era flag authorizes magic links: the Mailgun-era key must never
    // silently enable them on a domain whose tracking configuration was never verified.
    private bool TrackingConfirmed =>
        bool.TryParse(configuration["PatientPortal:EmailTrackingDisabled"], out var disabled) && disabled;

    public bool IsReady
    {
        get
        {
            if (!TrackingConfirmed)
                return false;
            // With stored per-organization accounts the real check runs inside SendAsync; without
            // them the platform Resend:* configuration decides, as before.
            return gate.ChannelReady("email") || accountConfiguration?.StoredAccounts == true;
        }
    }

    public async Task<bool> SendAsync(Guid organizationId, string email, Uri link, CancellationToken ct)
    {
        const string channel = "email";
        EmailAccount? account = null;
        if (accountSource is not null && organizationId != Guid.Empty)
        {
            try
            {
                account = await accountSource.LoadAsync(organizationId, ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                return false;
            }
        }
        using var scope = accountConfiguration?.Begin(
            EmailAccountSettings.For(account, configuration["Communications:Delivery:Mode"])
        );
        if (!TrackingConfirmed || !gate.ChannelReady("email"))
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
                "GabineteFlow",
                organizationId
            ),
            ct
        );
        if (result.Outcome is DeliveryOutcome.Rejected or DeliveryOutcome.NotAttempted)
            await safeguards.ReleaseAsync(organizationId, id, channel, ct);
        await safeguards.RecordOutcomeAsync(channel, result.Outcome, ct);
        return result.Outcome is DeliveryOutcome.Accepted or DeliveryOutcome.Unknown;
    }
}
