namespace GabineteFlow.Communications;

/// <summary>The Resend account of one organization, stored encrypted by the Admin panel
/// (Integrações → Resend). Secrets never leave this record in plaintext logs or views.</summary>
public sealed record EmailAccount(
    string ApiKey,
    string FromEmail,
    string? FromName,
    string? ReplyTo,
    string? BaseUrl,
    string? WebhookSigningSecret
);

/// <summary>Host-owned storage of the email account belonging to one organization. Mirrors
/// <see cref="ISmsAccountSource"/>: null means no stored account and the platform Resend:*
/// configuration from the environment applies.</summary>
public interface IEmailAccountSource
{
    Task<EmailAccount?> LoadAsync(Guid organizationId, CancellationToken ct);
}

/// <summary>One active stored Resend account and its webhook signing secret (whsec_...), for
/// account-scoped Svix verification. <see cref="Secret"/> is null when the account has none
/// configured: the organization still counts as having its own Resend account, so the platform
/// secret must never authorize updates to its outbox rows. The platform
/// Resend:WebhookSigningSecret from configuration is always tried too, scoped to organizations
/// without a stored Resend account.</summary>
public sealed record ResendWebhookSecret(Guid OrganizationId, string? Secret);

public interface IResendWebhookSecrets
{
    Task<IReadOnlyList<ResendWebhookSecret>> LoadAsync(CancellationToken ct);
}

internal static class EmailAccountSettings
{
    internal const string ResendDefaultBaseUrl = "https://api.resend.com";

    /// <summary>Configuration overlay of one organization's Resend account inside
    /// <see cref="SmsAccountConfiguration.Begin"/>. The global delivery mode still gates the channel;
    /// without a stored account only the mode is pinned so the platform Resend:* values keep applying.</summary>
    internal static IReadOnlyDictionary<string, string?> For(EmailAccount? account, string? mode)
    {
        var settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(mode))
        {
            settings["Communications:Delivery:Mode"] = mode;
        }

        if (account is not null)
        {
            settings["Resend:ApiKey"] = account.ApiKey;
            settings["Resend:FromEmail"] = account.FromEmail;
            settings["Resend:FromName"] = account.FromName ?? "";
            settings["Resend:ReplyTo"] = account.ReplyTo ?? "";
            settings["Resend:BaseUrl"] = string.IsNullOrWhiteSpace(account.BaseUrl)
                ? ResendDefaultBaseUrl
                : account.BaseUrl.Trim();
            // Always overwrite so a stored account without a signing secret never inherits the platform secret.
            settings["Resend:WebhookSigningSecret"] = account.WebhookSigningSecret ?? "";
        }

        return settings;
    }

    /// <summary>Merges the per-channel account overlays of one organization; SMS keys win on conflict
    /// (the uSendit account owns Communications:Delivery:Mode when both exist).</summary>
    internal static IReadOnlyDictionary<string, string?>? Merge(
        IReadOnlyDictionary<string, string?>? sms,
        IReadOnlyDictionary<string, string?>? email
    )
    {
        if (email is null || email.Count == 0)
        {
            return sms;
        }

        if (sms is null || sms.Count == 0)
        {
            return email;
        }

        var merged = new Dictionary<string, string?>(email, StringComparer.OrdinalIgnoreCase);
        foreach (var pair in sms)
        {
            merged[pair.Key] = pair.Value;
        }

        return merged;
    }
}
