namespace GabineteFlow.Communications;

/// <summary>Internal SMS credits of each organization, drawn from the platform's uSendit account.
/// Every operation is keyed by the outbox message, so repeating it never charges or refunds twice.</summary>
internal interface ISmsCredits
{
    /// <summary>Debits the estimate before any provider call. True also when this message was already reserved.</summary>
    Task<bool> TryReserveAsync(Guid organizationId, Guid messageId, int credits, CancellationToken ct);

    /// <summary>Returns the reservation of a message that certainly did not leave (rejected or never attempted).</summary>
    Task RefundAsync(Guid organizationId, Guid messageId, string reason, CancellationToken ct);

    /// <summary>Aligns the reservation with what the provider reports it charged (null settles the reserved amount).</summary>
    Task SettleAsync(Guid organizationId, Guid messageId, int? creditsSpent, CancellationToken ct);

    /// <summary>null when the organization has no wallet yet.</summary>
    Task<int?> BalanceAsync(Guid organizationId, CancellationToken ct);

    /// <summary>Terminal failed/cancelled SMS messages that still hold an unrefunded wallet debit.</summary>
    Task<IReadOnlyList<(Guid OrganizationId, Guid MessageId)>> ListPendingRefundsAsync(
        Microsoft.EntityFrameworkCore.DbContext db,
        int batchSize,
        CancellationToken ct
    )
    {
        return Task.FromResult<IReadOnlyList<(Guid OrganizationId, Guid MessageId)>>([]);
    }

    /// <summary>Accepted SMS messages whose wallet reservation still awaits settlement at the reported charge.</summary>
    Task<IReadOnlyList<(Guid OrganizationId, Guid MessageId, int? CreditsSpent)>>
        ListPendingSettlementsAsync(
            Microsoft.EntityFrameworkCore.DbContext db,
            int batchSize,
            CancellationToken ct
        )
    {
        return Task.FromResult<
            IReadOnlyList<(Guid OrganizationId, Guid MessageId, int? CreditsSpent)>
        >([]);
    }
}

internal readonly record struct RecipientReservation(bool Acquired, TimeSpan? IntervalRemaining = null);

/// <summary>Persistent recipient and event reservation taken before an attempt.</summary>
internal interface IRecipientCooldown
{
    Task<RecipientReservation> ReserveAsync(
        Guid organizationId,
        string channel,
        string recipient,
        string eventKey,
        string? clientId,
        CancellationToken ct
    );

    /// <summary>Frees the reservation of an event whose message provably never left (no connection to the
    /// provider), so a later attempt can send it. Never call it after a request that may have arrived.</summary>
    Task ReleaseAsync(Guid organizationId, string channel, string eventKey, CancellationToken ct);
}

/// <summary>Switch over every real delivery. Production reads <see cref="DeliveryConfiguration"/>; only tests substitute it.</summary>
internal interface IDeliveryGate
{
    /// <summary>At least one channel can send.</summary>
    bool SendingEnabled { get; }

    /// <summary>This channel ("sms" or "email") is fully configured and may send.</summary>
    bool ChannelReady(string channel)
    {
        return SendingEnabled;
    }
}

/// <summary>Uses the uSendit pricing in the API spec (5.2.4): 1 credit per segment in Portugal, 4 elsewhere,
/// overridable because the provider may change them.</summary>
internal sealed record SmsPricing(int CreditsPerSegmentPortugal = 1, int CreditsPerSegmentInternational = 4)
{
    public long Credits(string msisdn, int segments)
    {
        return (long)segments
            * (
                msisdn.StartsWith("351", StringComparison.Ordinal)
                    ? CreditsPerSegmentPortugal
                    : CreditsPerSegmentInternational
            );
    }
}
