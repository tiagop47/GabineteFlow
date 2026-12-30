using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Communications;

public interface IWaitlistOfferEmailDelivery
{
    Task<bool> SendAsync(WaitlistOfferEmailRequest request, CancellationToken ct);
}

public sealed record WaitlistOfferEmailRequest(
    Guid OrganizationId,
    Guid ClinicId,
    Guid PatientId,
    string ClinicName,
    string RecipientEmail,
    string ServiceName,
    string PractitionerName,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string TimeZone,
    DateTimeOffset ExpiresAtUtc,
    Uri Link
);

internal sealed class WaitlistOfferEmailDelivery(
    IDeliveryGate gate,
    ISendSafeguards safeguards,
    IEmailGateway gateway,
    IConfiguration configuration,
    SmsAccountConfiguration? accountConfiguration = null,
    IEmailAccountSource? accountSource = null,
    ILogger<WaitlistOfferEmailDelivery>? logger = null,
    ICommunicationsLicensing? licensing = null,
    IServiceScopeFactory? scopeFactory = null
) : IWaitlistOfferEmailDelivery
{
    public async Task<bool> SendAsync(WaitlistOfferEmailRequest request, CancellationToken ct)
    {
        const string channel = "email";
        var organization = request.OrganizationId;
        if (!await EligibleAsync(request, ct))
            return false;

        EmailAccount? account = null;
        if (accountSource is not null)
        {
            try
            {
                account = await accountSource.LoadAsync(organization, ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                logger?.LogWarning(
                    "Waitlist email account unavailable for organization {OrganizationId}",
                    organization
                );
                return false;
            }
        }

        using var scope = accountConfiguration?.Begin(
            EmailAccountSettings.For(account, configuration["Communications:Delivery:Mode"])
        );
        if (
            !gate.ChannelReady(channel)
            || !safeguards.RecipientAllowed(channel, request.RecipientEmail)
            || await safeguards.BlockedUntilAsync(channel, ct) is not null
        )
            return false;

        var message = BuildEmail(request);
        if (!await safeguards.TryConsumeQuotaAsync(organization, message.MessageId, channel, 1, ct))
            return false;

        var result = await gateway.SendAsync(message, ct);
        if (result.Outcome is DeliveryOutcome.Rejected or DeliveryOutcome.NotAttempted)
            await safeguards.ReleaseAsync(organization, message.MessageId, channel, ct);

        await safeguards.RecordOutcomeAsync(channel, result.Outcome, ct);
        return result.Outcome == DeliveryOutcome.Accepted;
    }

    private async Task<bool> EligibleAsync(WaitlistOfferEmailRequest request, CancellationToken ct)
    {
        if (licensing is null || scopeFactory is null)
            return false;

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var channelLicensing = licensing ?? scope.ServiceProvider.GetService<ICommunicationsLicensing>();
            if (
                channelLicensing is null
                || !await channelLicensing.IsChannelLicensedAsync(request.OrganizationId, "email", ct)
            )
                return false;

            var db = scope.ServiceProvider.GetRequiredService<ICommunicationsDatabase>().Context;
            var settings = await db.Set<CommunicationSettings>()
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.ClinicId == request.ClinicId, ct);
            if (settings is null || !settings.EmailEnabled)
                return false;

            var stored = await db.Set<CommunicationPreferences>()
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    x => x.OrganizationId == request.OrganizationId && x.PatientId == request.PatientId,
                    ct
                );
            var preferences = new RecipientPreferences(
                false,
                new ChannelPreferences(false, false),
                new ChannelPreferences(
                    stored?.TransactionalEmailAllowed ?? true,
                    stored?.PromotionalEmailConsent ?? false
                )
            );
            return CommunicationPolicy.EvaluatePreferences(
                CommunicationChannel.Email,
                CommunicationPurpose.Transactional,
                preferences
            )
                is null;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            logger?.LogWarning(
                "Waitlist email eligibility unavailable for organization {OrganizationId}",
                request.OrganizationId
            );
            return false;
        }
    }

    private static EmailSubmission BuildEmail(WaitlistOfferEmailRequest request)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(request.TimeZone);
        var culture = CultureInfo.GetCultureInfo("pt-PT");
        string Local(DateTimeOffset instant) =>
            TimeZoneInfo.ConvertTime(instant, zone).ToString("dd'/'MM'/'yyyy 'às' HH:mm", culture);

        var clinic = request.ClinicName.Replace("\r", "").Replace("\n", "").Trim();
        var invitation = $"Há uma vaga para {request.ServiceName} com {request.PractitionerName}.";
        var time =
            $"A sessão começa a {Local(request.StartsAt)} e termina a {Local(request.EndsAt)} (hora local do gabinete).";
        var expiry =
            $"Pode responder até {Local(request.ExpiresAtUtc)}. A vaga fica para quem confirmar primeiro.";
        const string privacy = "Esta ligação é pessoal. Não a partilhe.";
        var url = request.Link.AbsoluteUri;
        var text = $"""
            {clinic}

            Olá,

            {invitation}
            {time}

            {expiry}
            Para aceitar ou recusar a vaga, abra a ligação abaixo.
            {url}

            {privacy}
            """;
        var html = $"""
            <!doctype html>
            <html lang="pt-PT">
              <head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"></head>
              <body style="font:16px/1.5 Arial,sans-serif;color:#17251E;background:#F7F7F5;padding:20px">
                <main style="max-width:560px;margin:auto;background:#FFFFFF;padding:24px;border-radius:12px">
                  <strong style="color:#1B4332">{WebUtility.HtmlEncode(clinic)}</strong>
                  <h1 style="font-size:24px">Surgiu uma vaga</h1>
                  <p>Olá,</p>
                  <p>{WebUtility.HtmlEncode(invitation)}<br>{WebUtility.HtmlEncode(time)}</p>
                  <p>{WebUtility.HtmlEncode(expiry)}</p>
                  <a href="{WebUtility.HtmlEncode(
                url
            )}" style="display:inline-block;background:#1B4332;color:#FFFFFF;padding:12px 20px;border-radius:8px;text-decoration:none">Aceitar ou recusar a vaga</a>
                  <p style="font-size:14px">{WebUtility.HtmlEncode(privacy)}</p>
                </main>
              </body>
            </html>
            """;
        return new(
            Guid.NewGuid(),
            request.RecipientEmail,
            null,
            $"Surgiu uma vaga — {clinic}",
            text,
            "GabineteFlow",
            request.OrganizationId,
            html
        );
    }
}
