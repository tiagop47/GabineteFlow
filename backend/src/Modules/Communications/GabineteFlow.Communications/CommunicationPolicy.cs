using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Communications;

internal enum CommunicationPurpose
{
    Transactional,
    Promotional,
}

internal enum CommunicationChannel
{
    Sms,
    Email,
}

internal sealed record ChannelPreferences(bool TransactionalAllowed, bool PromotionalConsent);

internal sealed record RecipientPreferences(
    bool BlockedAll,
    ChannelPreferences Sms,
    ChannelPreferences Email
);

/// <summary>Daily local time window, including its start and excluding its end; may cross midnight.</summary>
internal sealed record QuietHours
{
    public QuietHours(TimeOnly start, TimeOnly end)
    {
        if (start == end)
        {
            throw new DomainException("O início e fim do período de silêncio devem ser diferentes.");
        }

        Start = start;
        End = end;
    }

    public TimeOnly Start { get; }
    public TimeOnly End { get; }

    public bool Contains(TimeOnly localTime)
    {
        return Start < End ? localTime >= Start && localTime < End : localTime >= Start || localTime < End;
    }
}

/// <summary>All facts must be resolved by trusted server state, never client-supplied permission flags.</summary>
internal sealed record CommunicationPolicyContext(
    CommunicationChannel Channel,
    CommunicationPurpose Purpose,
    bool SendingEnabled,
    bool OrganizationEnabled,
    bool CommunicationsLicensed,
    bool SmsLicensed,
    bool EmailLicensed,
    bool Authorized,
    bool ChannelEnabled,
    bool HasRecipient,
    RecipientPreferences Preferences,
    TimeOnly LocalTime,
    QuietHours? QuietHours = null
);

internal sealed record CommunicationPolicyDecision(bool Allowed, string Code);

/// <summary>Pure eligibility checks. Allowed does not replace persistent cooldown, idempotency or budget reservation.</summary>
internal static class CommunicationPolicy
{
    public static CommunicationPolicyDecision Evaluate(CommunicationPolicyContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.SendingEnabled)
        {
            return Deny("communications_disabled");
        }

        if (!context.OrganizationEnabled)
        {
            return Deny("organization_disabled");
        }

        if (!context.Authorized)
        {
            return Deny("not_authorized");
        }

        if (!Enum.IsDefined(context.Channel) || !Enum.IsDefined(context.Purpose))
        {
            return Deny("invalid_channel_or_purpose");
        }

        if (
            !context.CommunicationsLicensed
            || !(context.Channel == CommunicationChannel.Sms ? context.SmsLicensed : context.EmailLicensed)
        )
        {
            return Deny("module_not_licensed");
        }

        if (!context.ChannelEnabled)
        {
            return Deny("channel_disabled");
        }

        if (!context.HasRecipient)
        {
            return Deny("recipient_missing");
        }

        if (EvaluatePreferences(context.Channel, context.Purpose, context.Preferences) is { } denial)
        {
            return denial;
        }

        if (context.QuietHours?.Contains(context.LocalTime) == true)
        {
            return Deny("quiet_hours");
        }

        return new CommunicationPolicyDecision(true, "eligible");
    }

    internal static CommunicationPolicyDecision? EvaluatePreferences(
        CommunicationChannel channel,
        CommunicationPurpose purpose,
        RecipientPreferences recipient
    )
    {
        if (recipient.BlockedAll)
        {
            return Deny("recipient_opted_out");
        }

        var preferences = channel == CommunicationChannel.Sms ? recipient.Sms : recipient.Email;
        if (purpose == CommunicationPurpose.Promotional && !preferences.PromotionalConsent)
        {
            return Deny("promotional_consent_required");
        }

        if (purpose == CommunicationPurpose.Transactional && !preferences.TransactionalAllowed)
        {
            return Deny("transactional_disabled");
        }

        return null;
    }

    private static CommunicationPolicyDecision Deny(string code)
    {
        return new CommunicationPolicyDecision(false, code);
    }
}
