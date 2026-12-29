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
            3,
            "actor-1",
            Now,
            true,
            5,
            2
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
            4,
            "actor-1",
            Now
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
                2,
                "actor-1",
                Now,
                true,
                5,
                null
            )
        );
        Assert.Throws<DomainException>(() =>
            SessionPackLedgerEntry.Consume(
                clinic,
                pack,
                patient,
                appointment,
                "idem-zero-granted",
                0,
                "actor-1",
                Now,
                false,
                0,
                1
            )
        );
        Assert.Throws<DomainException>(() =>
            SessionPackLedgerEntry.Consume(
                clinic,
                pack,
                patient,
                appointment,
                "idem-negative-consumed",
                2,
                "actor-1",
                Now,
                false,
                3,
                -1
            )
        );
    }
}
