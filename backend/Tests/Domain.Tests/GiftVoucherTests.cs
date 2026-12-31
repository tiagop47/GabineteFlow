using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Tests;

public sealed class GiftVoucherTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);

    private static GiftVoucher Voucher(
        decimal amount = 100m,
        DateTimeOffset? expiresAt = null,
        PaymentMethod method = PaymentMethod.Card
    ) =>
        new(
            Guid.NewGuid(),
            amount,
            method,
            "actor-1",
            Now,
            $"key-{Guid.NewGuid():N}",
            "Destinatária",
            "Comprador",
            "Nota",
            expiresAtUtc: expiresAt
        );

    [Fact]
    public void Issue_generates_an_unambiguous_code_and_starts_active()
    {
        var voucher = Voucher();

        Assert.Matches(
            "^VALE-[ABCDEFGHJKLMNPQRSTUVWXYZ23456789]{4}-[ABCDEFGHJKLMNPQRSTUVWXYZ23456789]{4}$",
            voucher.Code
        );
        Assert.Equal(100m, voucher.InitialAmount);
        Assert.Equal(100m, voucher.RemainingAmount);
        Assert.Equal(1, voucher.Version);
        Assert.Equal("Active", voucher.StatusAt(Now));
        Assert.Equal("Active", voucher.StatusAt(Now.AddDays(30)));
    }

    [Fact]
    public void GenerateCode_never_uses_ambiguous_characters()
    {
        for (var i = 0; i < 200; i++)
        {
            var code = GiftVoucher.GenerateCode();
            Assert.Equal(14, code.Length);
            var payload = code[5..].Replace("-", "", StringComparison.Ordinal);
            Assert.Equal(8, payload.Length);
            Assert.All(payload, c => Assert.Contains(c, "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"));
        }
    }

    [Fact]
    public void Partial_and_full_redemptions_decrement_the_balance_and_bump_the_version()
    {
        var voucher = Voucher();

        voucher.Redeem(40.50m, Now);
        Assert.Equal(59.50m, voucher.RemainingAmount);
        Assert.Equal(2, voucher.Version);
        Assert.Equal("Active", voucher.StatusAt(Now));

        voucher.Redeem(59.50m, Now);
        Assert.Equal(0m, voucher.RemainingAmount);
        Assert.Equal("Redeemed", voucher.StatusAt(Now));
    }

    [Fact]
    public void Redeem_rejects_more_than_the_remaining_balance()
    {
        var voucher = Voucher(50m);
        voucher.Redeem(40m, Now);

        Assert.Throws<ConflictException>(() => voucher.Redeem(10.01m, Now));
        Assert.Equal(10m, voucher.RemainingAmount);
    }

    [Fact]
    public void Redeem_rejects_voided_expired_and_non_positive_amounts()
    {
        var voided = Voucher();
        voided.Void("actor-1", "Engano", Now);
        Assert.Throws<ConflictException>(() => voided.Redeem(1m, Now));

        var expired = Voucher(expiresAt: Now.AddDays(-1));
        Assert.Equal("Expired", expired.StatusAt(Now));
        Assert.Throws<ConflictException>(() => expired.Redeem(1m, Now));

        var voucher = Voucher();
        Assert.Throws<DomainException>(() => voucher.Redeem(0m, Now));
        Assert.Throws<DomainException>(() => voucher.Redeem(-5m, Now));
    }

    [Fact]
    public void Void_accepts_an_untouched_voucher_and_retires_the_balance()
    {
        var voucher = Voucher();

        voucher.Void("admin-1", "  Emitido por engano  ", Now);

        Assert.NotNull(voucher.VoidedAtUtc);
        Assert.Equal("admin-1", voucher.VoidedBy);
        Assert.Equal("Emitido por engano", voucher.VoidReason);
        Assert.Equal(0m, voucher.RemainingAmount);
        Assert.Equal("Voided", voucher.StatusAt(Now));
        Assert.Equal(2, voucher.Version);
    }

    [Fact]
    public void Void_rejects_a_partially_redeemed_or_already_voided_voucher()
    {
        var redeemed = Voucher();
        redeemed.Redeem(1m, Now);
        Assert.Throws<ConflictException>(() => redeemed.Void("admin-1", "Engano", Now));

        var voided = Voucher();
        voided.Void("admin-1", "Engano", Now);
        Assert.Throws<ConflictException>(() => voided.Void("admin-1", "Outra vez", Now));
    }

    [Theory]
    [InlineData("  ", "Engano")]
    [InlineData("admin-1", "  ")]
    public void Void_rejects_invalid_actor_or_reason_without_mutating_the_voucher(string actor, string reason)
    {
        var voucher = Voucher();

        Assert.Throws<DomainException>(() => voucher.Void(actor, reason, Now));

        Assert.Equal("Active", voucher.StatusAt(Now));
        Assert.Null(voucher.VoidedAtUtc);
        Assert.Null(voucher.VoidedBy);
        Assert.Null(voucher.VoidReason);
        Assert.Equal(100m, voucher.RemainingAmount);
        Assert.Equal(1, voucher.Version);
    }

    [Fact]
    public void StatusAt_keeps_a_fully_redeemed_voucher_as_redeemed_after_expiry()
    {
        var voucher = Voucher(expiresAt: Now.AddDays(5));

        voucher.Redeem(100m, Now);

        Assert.Equal("Redeemed", voucher.StatusAt(Now));
        Assert.Equal("Redeemed", voucher.StatusAt(Now.AddDays(10)));
    }

    [Fact]
    public void Redeem_rejects_amounts_with_more_than_two_decimal_places()
    {
        var voucher = Voucher(50m);

        Assert.Throws<DomainException>(() => voucher.Redeem(10.005m, Now));
        Assert.Throws<DomainException>(() => voucher.Redeem(0.001m, Now));
        Assert.Equal(50m, voucher.RemainingAmount);
    }

    [Fact]
    public void Void_rejects_an_expired_voucher()
    {
        var expired = Voucher(expiresAt: Now.AddMinutes(-1));

        Assert.Throws<ConflictException>(() => expired.Void("admin-1", "Expirado", Now));
        Assert.Null(expired.VoidedAtUtc);
    }

    [Fact]
    public void Void_ledger_entry_has_null_idempotency_key()
    {
        var entry = GiftVoucherLedgerEntry.Void(Guid.NewGuid(), Guid.NewGuid(), 50m, "admin-1", Now);

        Assert.Null(entry.IdempotencyKey);
        Assert.Equal(GiftVoucherLedgerKind.Void, entry.Kind);
        Assert.Equal(-50m, entry.Delta);
        Assert.Equal(0m, entry.BalanceAfter);
    }

    [Fact]
    public void Constructor_validates_amount_and_payment_method()
    {
        var clinic = Guid.NewGuid();
        Assert.Throws<DomainException>(() =>
            new GiftVoucher(clinic, 0m, PaymentMethod.Cash, "actor", Now, "k1")
        );
        Assert.Throws<DomainException>(() =>
            new GiftVoucher(clinic, GiftVoucher.MaxAmount + 0.01m, PaymentMethod.Cash, "actor", Now, "k2")
        );
        Assert.Throws<DomainException>(() =>
            new GiftVoucher(clinic, 10.005m, PaymentMethod.Cash, "actor", Now, "k3")
        );
        Assert.Throws<DomainException>(() =>
            new GiftVoucher(clinic, 10m, (PaymentMethod)99, "actor", Now, "k4")
        );
    }
}
