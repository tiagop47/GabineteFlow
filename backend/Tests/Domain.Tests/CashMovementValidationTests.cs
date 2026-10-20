using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Tests;

public sealed class CashMovementValidationTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    [InlineData(999, 1)]
    [InlineData(1, 0)]
    [InlineData(1, -1)]
    [InlineData(1, 999)]
    public void Undefined_financial_enums_are_rejected_before_persistence(int type, int method)
    {
        Assert.Throws<DomainException>(() =>
            CashMovement.Create(
                Guid.NewGuid(),
                (CashMovementType)type,
                (PaymentMethod)method,
                100m,
                "Movement",
                "actor",
                DateTimeOffset.UtcNow
            )
        );
    }
}
