using System.Globalization;
using System.Net;
using GabineteFlow.Domain.Entities;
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

        var result = await SendToCurrentRecipientAsync(request, message, account, ct);
        if (result is null)
        {
            await safeguards.ReleaseAsync(organization, message.MessageId, channel, ct);
            return false;
        }

        if (result.Outcome is DeliveryOutcome.Rejected or DeliveryOutcome.NotAttempted)
            await safeguards.ReleaseAsync(organization, message.MessageId, channel, ct);

        await safeguards.RecordOutcomeAsync(channel, result.Outcome, ct);
        return result.Outcome == DeliveryOutcome.Accepted;
    }

    private async Task<bool> EligibleAsync(WaitlistOfferEmailRequest request, CancellationToken ct)
    {
        if (scopeFactory is null)
            return false;

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var effectiveLicensing =
                licensing ?? scope.ServiceProvider.GetService<ICommunicationsLicensing>();
            if (
                effectiveLicensing is null
                || !await effectiveLicensing.IsChannelLicensedAsync(request.OrganizationId, "email", ct)
            )
                return false;

            var db = scope.ServiceProvider.GetRequiredService<ICommunicationsDatabase>().Context;
            var settings = await db.Set<CommunicationSettings>()
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.ClinicId == request.ClinicId, ct);
            return settings is { EmailEnabled: true } && await RecipientEligibleAsync(db, request, ct);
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

    private async Task<GatewayResult?> SendToCurrentRecipientAsync(
        WaitlistOfferEmailRequest request,
        EmailSubmission message,
        EmailAccount? account,
        CancellationToken ct
    )
    {
        if (scopeFactory is null)
            return null;

        var recipientConfirmed = false;
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ICommunicationsDatabase>().Context;
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await db.LockPatientMessagesAsync(request.OrganizationId, request.PatientId, ct);
            // Contact edits can bypass the advisory lock. Hold the patient row through submission.
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                SELECT 1 FROM "Patients" WHERE "Id" = {request.PatientId}
                AND "OrganizationId" = {request.OrganizationId} FOR SHARE
                """,
                ct
            );
            recipientConfirmed = await RecipientEligibleAsync(db, request, ct);
            if (!recipientConfirmed)
                return null;

            return gateway is ResendEmailGateway resend
                ? await resend.SendWithAccountAsync(message, account, ct)
                : await gateway.SendAsync(message, ct);
        }
        catch (Exception) when (!recipientConfirmed && !ct.IsCancellationRequested)
        {
            logger?.LogWarning(
                "Waitlist email recipient verification unavailable for organization {OrganizationId}",
                request.OrganizationId
            );
            return null;
        }
    }

    private static async Task<bool> RecipientEligibleAsync(
        DbContext db,
        WaitlistOfferEmailRequest request,
        CancellationToken ct
    )
    {
        var recipient = await (
            from patient in db.Set<Patient>().AsNoTracking()
            where patient.OrganizationId == request.OrganizationId && patient.Id == request.PatientId
            join preference in db.Set<CommunicationPreferences>().AsNoTracking()
                on new { patient.OrganizationId, PatientId = patient.Id } equals new
                {
                    preference.OrganizationId,
                    preference.PatientId,
                }
                into matchingPreferences
            from preferenceRow in matchingPreferences.DefaultIfEmpty()
            select new
            {
                patient.Active,
                patient.IsAnonymized,
                patient.Email,
                Stored = preferenceRow,
            }
        ).SingleOrDefaultAsync(ct);

        if (
            recipient is null
            || string.IsNullOrWhiteSpace(recipient.Email)
            || !string.Equals(
                recipient.Email.Trim(),
                request.RecipientEmail.Trim(),
                StringComparison.OrdinalIgnoreCase
            )
        )
            return false;

        var stored = recipient.Stored;
        var blockedAll =
            !recipient.Active
            || recipient.IsAnonymized
            || stored
                is {
                    TransactionalSmsAllowed: false,
                    TransactionalEmailAllowed: false,
                    PromotionalSmsConsent: false,
                    PromotionalEmailConsent: false,
                    BirthdaySmsAllowed: false
                };
        var preferences = new RecipientPreferences(
            blockedAll,
            new ChannelPreferences(
                stored?.TransactionalSmsAllowed ?? true,
                stored?.PromotionalSmsConsent ?? false
            ),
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
