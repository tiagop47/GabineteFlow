using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Communications;

public interface IPatientPortalLinkDelivery
{
    bool IsReady(Guid organizationId);

    Task<bool> SendAsync(
        Guid organizationId,
        string email,
        Uri link,
        CancellationToken ct,
        string? clinicName = null
    );
}

internal sealed class PatientPortalLinkDelivery(
    IDeliveryGate gate,
    ISendSafeguards safeguards,
    IEmailGateway gateway,
    IConfiguration configuration,
    SmsAccountConfiguration? accountConfiguration = null,
    IEmailAccountSource? accountSource = null,
    ILogger<PatientPortalLinkDelivery>? logger = null
) : IPatientPortalLinkDelivery
{
    // Only the explicit Resend-era flag authorizes magic links: the Mailgun-era key must never
    // silently enable them on a domain whose tracking configuration was never verified.
    private bool TrackingConfirmed =>
        bool.TryParse(configuration["PatientPortal:EmailTrackingDisabled"], out var disabled) && disabled;

    public bool IsReady(Guid organizationId)
    {
        if (!TrackingConfirmed)
        {
            return ReportFailure(organizationId, "tracking_not_confirmed");
        }

        // A stored account can override the platform credentials; check it inside SendAsync.
        return accountConfiguration?.StoredAccounts == true || ChannelReady(organizationId);
    }

    public async Task<bool> SendAsync(
        Guid organizationId,
        string email,
        Uri link,
        CancellationToken ct,
        string? clinicName = null
    )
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
                return ReportFailure(organizationId, "account_load_failed");
            }
        }

        using var scope = accountConfiguration?.Begin(
            EmailAccountSettings.For(account, configuration["Communications:Delivery:Mode"])
        );
        if (!TrackingConfirmed)
        {
            return ReportFailure(organizationId, "tracking_not_confirmed");
        }

        if (!ChannelReady(organizationId))
        {
            return false;
        }

        if (!safeguards.RecipientAllowed(channel, email))
        {
            return true;
        }

        var id = Guid.NewGuid();
        if (await safeguards.BlockedUntilAsync(channel, ct) is not null)
        {
            return ReportFailure(organizationId, "provider_blocked");
        }

        if (!await safeguards.TryConsumeQuotaAsync(organizationId, id, channel, 1, ct))
        {
            return ReportFailure(organizationId, "quota_exhausted");
        }

        var result = await gateway.SendAsync(BuildEmail(id, organizationId, email, link, clinicName), ct);
        if (result.Outcome is DeliveryOutcome.Rejected or DeliveryOutcome.NotAttempted)
        {
            await safeguards.ReleaseAsync(organizationId, id, channel, ct);
        }

        await safeguards.RecordOutcomeAsync(channel, result.Outcome, ct);
        return result.Outcome is DeliveryOutcome.Accepted or DeliveryOutcome.Unknown
            || ReportFailure(organizationId, "gateway_rejected");
    }

    private static EmailSubmission BuildEmail(
        Guid messageId,
        Guid organizationId,
        string email,
        Uri link,
        string? clinicName
    )
    {
        const string brand = "GabineteFlow";
        const string expiration = "Este link expira em 15 minutos e só pode ser usado uma vez.";
        const string unsolicited = "Se não pediu este acesso, pode ignorar este email com segurança.";
        var clinic = clinicName?.Replace("\r", "").Replace("\n", "").Trim();
        var displayName = string.IsNullOrEmpty(clinic) ? brand : clinic;
        var clinicSuffix = string.IsNullOrEmpty(clinic) ? "" : $" de {clinic}";
        var url = link.AbsoluteUri;
        var text = $"""
            Olá,

            Para aceder à sua Área de cliente{clinicSuffix}, abra este link:
            {url}

            {expiration}
            {unsolicited}
            """;

        var encodedName = WebUtility.HtmlEncode(displayName);
        var encodedSuffix = WebUtility.HtmlEncode(clinicSuffix);
        var encodedUrl = WebUtility.HtmlEncode(url);
        var html = $"""
            <!doctype html>
            <html lang="pt-PT">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <title>Aceder à sua Área de cliente</title>
            </head>
            <body style="margin: 0; padding: 0; background-color: #F7F7F5;">
              <table role="presentation" width="100%" cellspacing="0" cellpadding="0" border="0" bgcolor="#F7F7F5">
                <tr>
                  <td align="center" style="padding: 24px 12px;">
                    <!--[if mso]><table role="presentation" width="560" align="center" cellspacing="0" cellpadding="0" border="0"><tr><td><![endif]-->
                    <table role="presentation" width="100%" cellspacing="0" cellpadding="0" border="0" bgcolor="#FFFFFF"
                      style="max-width: 560px; table-layout: fixed; border: 1px solid #E5E7EB; border-radius: 12px;">
                      <tr>
                        <td align="left" style="padding: 28px; font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Arial, sans-serif; color: #17251E; font-size: 16px; line-height: 1.5;">
                          <p style="margin: 0 0 12px; color: #1B4332; font-size: 14px; font-weight: 600; overflow-wrap: anywhere;">{encodedName}</p>
                          <h1 style="margin: 0 0 16px; font-size: 26px; line-height: 1.25;">Aceder à sua Área de cliente</h1>
                          <p style="margin: 0 0 8px;">Olá,</p>
                          <p style="margin: 0 0 20px; overflow-wrap: anywhere;">Para aceder à sua Área de cliente{encodedSuffix}, selecione o botão abaixo.</p>
                          <table role="presentation" cellspacing="0" cellpadding="0" border="0">
                            <tr>
                              <td align="center" bgcolor="#1B4332" style="border-radius: 8px; mso-padding-alt: 14px 28px;">
                                <a href="{encodedUrl}" style="background-color: #1B4332; color: #FFFFFF; padding: 14px 28px; border-radius: 8px; text-decoration: none; font-weight: 600; display: inline-block; mso-padding-alt: 0;">Entrar na Área de cliente</a>
                              </td>
                            </tr>
                          </table>
                        </td>
                      </tr>
                      <tr>
                        <td style="padding: 0 28px 28px; font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Arial, sans-serif;">
                          <table role="presentation" width="100%" cellspacing="0" cellpadding="0" border="0">
                            <tr>
                              <td bgcolor="#F3F4F6" style="background-color: #F3F4F6; border-radius: 8px; padding: 12px 16px; color: #374151; font-size: 14px; line-height: 1.5;">
                                {expiration} {unsolicited}
                              </td>
                            </tr>
                          </table>
                          <p style="margin: 20px 0 4px; color: #4B5563; font-size: 13px; line-height: 1.5;">Se o botão não abrir, copie este endereço para o navegador:</p>
                          <a href="{encodedUrl}" style="color: #4B5563; font-size: 13px; line-height: 1.5; word-break: break-all; overflow-wrap: anywhere;">{encodedUrl}</a>
                        </td>
                      </tr>
                    </table>
                    <!--[if mso]></td></tr></table><![endif]-->
                  </td>
                </tr>
              </table>
            </body>
            </html>
            """;

        return new EmailSubmission(
            messageId,
            email,
            null,
            $"O seu link de acesso — {displayName}",
            text,
            brand,
            organizationId,
            html
        );
    }

    private bool ChannelReady(Guid organizationId)
    {
        var readiness = (gate as DeliveryConfiguration)?.Email;
        return (readiness?.Ready ?? gate.ChannelReady("email"))
            || ReportFailure(organizationId, "channel_not_ready", readiness?.Missing);
    }

    private bool ReportFailure(Guid organizationId, string reason, IReadOnlyList<string>? missing = null)
    {
        logger?.LogWarning(
            "Patient portal link delivery unavailable. OrganizationId={OrganizationId} Reason={Reason} Missing={Missing}",
            organizationId,
            reason,
            missing
        );
        return false;
    }
}
