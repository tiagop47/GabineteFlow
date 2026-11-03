using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;

namespace GabineteFlow.Admin.Tests.Domain;

public sealed class SubscriptionLifecycleTests
{
    private readonly DateTimeOffset _baseTime = new(2026, 10, 17, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ActiveSubscription_WithinPeriod_IsOperational()
    {
        var sub = new Subscription(
            Guid.NewGuid(),
            Guid.NewGuid(),
            SubscriptionStatus.Active,
            _baseTime.AddDays(-10),
            _baseTime.AddDays(20),
            maxActiveUsers: 5,
            gracePeriodDays: 3
        );

        Assert.True(sub.IsOperational(_baseTime));
        Assert.Equal(SubscriptionStatus.Active, sub.Status);
    }

    [Fact]
    public void ActiveSubscription_PastPeriodEnd_WithinGracePeriod_IsOperational()
    {
        var sub = new Subscription(
            Guid.NewGuid(),
            Guid.NewGuid(),
            SubscriptionStatus.Active,
            _baseTime.AddDays(-30),
            _baseTime.AddDays(-2), // 2 days past due
            maxActiveUsers: 5,
            gracePeriodDays: 5 // within 5 days grace period
        );

        Assert.True(sub.IsOperational(_baseTime));
    }

    [Theory]
    [InlineData(SubscriptionStatus.Active)]
    [InlineData(SubscriptionStatus.Trial)]
    [InlineData(SubscriptionStatus.PastDue)]
    public void LegacyPeriodEnd_never_expires_an_operational_subscription(SubscriptionStatus status)
    {
        var sub = new Subscription(
            Guid.NewGuid(),
            Guid.NewGuid(),
            status,
            _baseTime.AddDays(-30),
            _baseTime.AddDays(-6), // 6 days past due
            maxActiveUsers: 5,
            gracePeriodDays: 5 // 5 days grace period expired
        );

        Assert.True(sub.IsOperational(_baseTime.AddYears(10)));
        sub.Suspend("Manual suspension", _baseTime.AddYears(10));
        Assert.False(sub.IsOperational(_baseTime.AddYears(10)));
        sub.Reactivate();
        Assert.True(sub.IsOperational(_baseTime.AddYears(10)));
        sub.Cancel(_baseTime.AddYears(10));
        Assert.False(sub.IsOperational(_baseTime.AddYears(10)));
    }

    [Fact]
    public void Suspend_ImmediatelyBlocksOperationalAccess_AndRecordsReason()
    {
        var sub = new Subscription(
            Guid.NewGuid(),
            Guid.NewGuid(),
            SubscriptionStatus.Active,
            _baseTime.AddDays(-10),
            _baseTime.AddDays(20),
            maxActiveUsers: 5
        );

        sub.Suspend("Falta de pagamento e contacto sem resposta", _baseTime);

        Assert.Equal(SubscriptionStatus.Suspended, sub.Status);
        Assert.False(sub.IsOperational(_baseTime));
        Assert.Equal("Falta de pagamento e contacto sem resposta", sub.SuspensionReason);
        Assert.Equal(_baseTime, sub.SuspendedAt);
    }

    [Fact]
    public void Reactivate_RestoresOperationalState_AndClearsSuspension()
    {
        var sub = new Subscription(
            Guid.NewGuid(),
            Guid.NewGuid(),
            SubscriptionStatus.Active,
            _baseTime.AddDays(-10),
            _baseTime.AddDays(20),
            maxActiveUsers: 5
        );

        sub.Suspend("Manual suspension", _baseTime);
        Assert.False(sub.IsOperational(_baseTime));

        var newEnd = _baseTime.AddMonths(1);
        sub.Reactivate(newEnd);

        Assert.Equal(SubscriptionStatus.Active, sub.Status);
        Assert.True(sub.IsOperational(_baseTime));
        Assert.Null(sub.SuspensionReason);
        Assert.Null(sub.SuspendedAt);
        Assert.Equal(newEnd, sub.CurrentPeriodEnd);
    }

    [Fact]
    public void Suspend_WithoutReason_ThrowsValidationException()
    {
        var sub = new Subscription(
            Guid.NewGuid(),
            Guid.NewGuid(),
            SubscriptionStatus.Active,
            _baseTime.AddDays(-10),
            _baseTime.AddDays(20),
            maxActiveUsers: 5
        );

        Assert.Throws<AdminDomainException>(() => sub.Suspend("   ", _baseTime));
    }
}
