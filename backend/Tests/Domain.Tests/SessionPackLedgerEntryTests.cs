using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Tests;

public sealed class SessionPackLedgerEntryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Consume_stores_settlement_snapshot_in_dedicated_columns_and_leaves_reason_null()
    {
        var entry = SessionPackLedgerEntry.Consume(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            "idem-key-1",
            balanceAfter: 3,
            actorId: "actor-1",
            at: Now,
            settlementExplicitPack: true,
            grantedAfter: 5,
            consumedAfter: 2
        );

        Assert.Equal(SessionPackLedgerKind.Consume, entry.Kind);
        Assert.Equal(-1, entry.Delta);
        Assert.Equal(3, entry.BalanceAfter);
        Assert.Null(entry.Reason);
        Assert.True(entry.SettlementExplicitPack);
        Assert.Equal(5, entry.GrantedAfter);
        Assert.Equal(2, entry.ConsumedAfter);
    }

    [Fact]
    public void Consume_allows_omitting_settlement_snapshot_for_legacy_rows()
    {
        var entry = SessionPackLedgerEntry.Consume(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            "idem-key-legacy",
            balanceAfter: 4,
            actorId: "actor-1",
            at: Now
        );

        Assert.Null(entry.Reason);
        Assert.Null(entry.SettlementExplicitPack);
        Assert.Null(entry.GrantedAfter);
        Assert.Null(entry.ConsumedAfter);
    }

    [Fact]
    public void Consume_rejects_partial_or_out_of_range_settlement_snapshot()
    {
        var clinic = Guid.NewGuid();
        var pack = Guid.NewGuid();
        var patient = Guid.NewGuid();
        var appointment = Guid.NewGuid();

        Assert.Throws<DomainException>(() =>
            SessionPackLedgerEntry.Consume(
                clinic,
                pack,
                patient,
                appointment,
                "idem-partial",
                balanceAfter: 2,
                actorId: "actor-1",
                at: Now,
                settlementExplicitPack: true,
                grantedAfter: 5,
                consumedAfter: null
            )
        );
        Assert.Throws<DomainException>(() =>
            SessionPackLedgerEntry.Consume(
                clinic,
                pack,
                patient,
                appointment,
                "idem-zero-granted",
                balanceAfter: 0,
                actorId: "actor-1",
                at: Now,
                settlementExplicitPack: false,
                grantedAfter: 0,
                consumedAfter: 1
            )
        );
        Assert.Throws<DomainException>(() =>
            SessionPackLedgerEntry.Consume(
                clinic,
                pack,
                patient,
                appointment,
                "idem-negative-consumed",
                balanceAfter: 2,
                actorId: "actor-1",
                at: Now,
                settlementExplicitPack: false,
                grantedAfter: 3,
                consumedAfter: -1
            )
        );
    }
}
