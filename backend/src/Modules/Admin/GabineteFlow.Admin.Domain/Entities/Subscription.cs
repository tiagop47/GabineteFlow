using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Admin.Domain.Rules;

namespace GabineteFlow.Admin.Domain.Entities;

public sealed class Subscription
{
    private Subscription() { }

    public Subscription(
        Guid id,
        Guid organizationId,
        SubscriptionStatus status,
        DateTimeOffset startsAt,
        DateTimeOffset currentPeriodEnd,
        int maxActiveUsers = 3,
        int gracePeriodDays = 5
    )
    {
        Id = CommercialRules.Identifier(id, "Subscrição");
        OrganizationId = CommercialRules.Identifier(organizationId, "Organização");
        Status = status;
        StartsAt = startsAt.ToUniversalTime();
        CurrentPeriodEnd = currentPeriodEnd.ToUniversalTime();
        MaxActiveUsers = CommercialRules.Positive(maxActiveUsers, "Limite de utilizadores ativos");
        GracePeriodDays = Math.Max(0, gracePeriodDays);
    }

    public Guid Id { get; private set; }
    public Guid OrganizationId { get; private set; }
    public SubscriptionStatus Status { get; private set; }
    public DateTimeOffset StartsAt { get; private set; }
    public DateTimeOffset CurrentPeriodEnd { get; private set; }
    public int MaxActiveUsers { get; private set; } = 3;
    public int GracePeriodDays { get; private set; } = 5;
    public DateTimeOffset? SuspendedAt { get; private set; }
    public string? SuspensionReason { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }

    public bool IsOperational(DateTimeOffset now)
    {
        return IsOperational(Status, StartsAt, CurrentPeriodEnd, GracePeriodDays, now);
    }

    public static bool IsOperational(
        SubscriptionStatus status,
        DateTimeOffset startsAt,
        DateTimeOffset currentPeriodEnd,
        int gracePeriodDays,
        DateTimeOffset now
    )
    {
        var utcNow = now.ToUniversalTime();
        if (status is SubscriptionStatus.Suspended or SubscriptionStatus.Cancelled)
        {
            return false;
        }

        if (utcNow < startsAt)
        {
            return false;
        }

        // Legacy billing dates remain stored, but only an explicit suspension/cancellation stops service.
        return status is SubscriptionStatus.Active or SubscriptionStatus.Trial or SubscriptionStatus.PastDue;
    }

    public void Suspend(string reason, DateTimeOffset now)
    {
        if (Status == SubscriptionStatus.Cancelled)
        {
            throw new AdminDomainException("Uma subscrição cancelada não pode ser suspensa.");
        }

        Status = SubscriptionStatus.Suspended;
        SuspendedAt = now.ToUniversalTime();
        SuspensionReason = CommercialRules.Text(reason, 250, "Motivo da suspensão");
    }

    public void Reactivate(DateTimeOffset? newPeriodEnd = null)
    {
        if (Status == SubscriptionStatus.Cancelled)
        {
            throw new AdminDomainException("Uma subscrição cancelada não pode ser reativada.");
        }

        Status = SubscriptionStatus.Active;
        SuspendedAt = null;
        SuspensionReason = null;
        if (newPeriodEnd.HasValue)
        {
            CurrentPeriodEnd = newPeriodEnd.Value.ToUniversalTime();
        }
    }

    public void MarkPastDue()
    {
        if (Status is not (SubscriptionStatus.Active or SubscriptionStatus.Trial))
        {
            throw new AdminDomainException("Apenas subscrições ativas podem transitar para PastDue.");
        }

        Status = SubscriptionStatus.PastDue;
    }

    public void Cancel(DateTimeOffset now)
    {
        Status = SubscriptionStatus.Cancelled;
        CancelledAt = now.ToUniversalTime();
    }

    public void UpdateLimits(int maxActiveUsers, int gracePeriodDays)
    {
        MaxActiveUsers = CommercialRules.Positive(maxActiveUsers, "Limite de utilizadores ativos");
        GracePeriodDays = Math.Max(0, gracePeriodDays);
    }
}
