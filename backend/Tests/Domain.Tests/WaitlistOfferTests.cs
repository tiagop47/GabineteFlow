using System.Security.Cryptography;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Domain.Security;
using GabineteFlow.Scheduling.SmartScheduling;

namespace GabineteFlow.Domain.Tests;

public sealed class WaitlistOfferTests
{
    private static readonly DateTimeOffset Now = new(2031, 7, 1, 9, 0, 0, TimeSpan.FromHours(1));

    private static WaitlistOffer Offer(int duration = 30, int expiry = 60) =>
        new(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            Now.AddHours(2),
            Now.AddHours(2).AddMinutes(duration),
            Now,
            Now.AddMinutes(expiry)
        );

    [Fact]
    public void Token_is_domain_separated_url_safe_and_authenticates_the_deadline_even_after_expiry()
    {
        var offer = Offer();
        var signingKey = RandomNumberGenerator.GetBytes(32);
        var key = WaitlistOfferToken.DeriveKey(signingKey);
        Assert.Equal(HMACSHA256.HashData(signingKey, "gabineteflow:waitlist-offer:v1:"u8), key);
        var token = WaitlistOfferToken.Create(
            offer.ClinicId,
            offer.Id,
            offer.StartsAt,
            offer.ExpiresAtUtc,
            key
        );
        Assert.Matches("^[A-Za-z0-9_-]+$", token);
        Assert.True(WaitlistOfferToken.TryValidate(token, key, out var payload));
        Assert.Equal(offer.ClinicId, payload.ClinicId);
        Assert.Equal(offer.Id, payload.OfferId);
        Assert.Equal(offer.StartsAt.ToUnixTimeSeconds(), payload.StartsAtUnixSeconds);
        Assert.Equal(offer.ExpiresAtUtc, payload.ExpiresAt);
        Assert.Equal("Expired", offer.EffectiveStatus(payload.ExpiresAt.AddSeconds(1)));
        Assert.False(AppointmentConfirmationToken.TryValidate(token, signingKey, out _));
        var confirmation = AppointmentConfirmationToken.Create(
            offer.ClinicId,
            offer.Id,
            offer.StartsAt,
            offer.ExpiresAtUtc,
            signingKey
        );
        Assert.False(WaitlistOfferToken.TryValidate(confirmation, key, out _));
        Assert.False(WaitlistOfferToken.TryValidate(token, RandomNumberGenerator.GetBytes(32), out _));
        Assert.False(WaitlistOfferToken.TryValidate(token, [], out _));
        Assert.Throws<ArgumentException>(() => WaitlistOfferToken.DeriveKey([]));
        foreach (var index in new[] { 0, 9, 34, 56, 70, token.Length - 1 })
        {
            var tampered = token.ToCharArray();
            tampered[index] = tampered[index] == 'A' ? 'B' : 'A';
            Assert.False(WaitlistOfferToken.TryValidate(new string(tampered), key, out _));
        }
        foreach (var invalid in new[] { "", token[..^1], token + "=", "+" + token[1..] })
            Assert.False(WaitlistOfferToken.TryValidate(invalid, key, out _));
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(-1, 60)]
    [InlineData(30, 0)]
    [InlineData(30, -1)]
    [InlineData(30, 121)]
    public void Rejects_invalid_windows(int duration, int expiry) =>
        Assert.Throws<DomainException>(() => Offer(duration, expiry));

    [Theory]
    [InlineData("Claimed")]
    [InlineData("Declined")]
    [InlineData("Cancelled")]
    [InlineData("Expired")]
    public void Only_pending_offers_can_transition(string status)
    {
        var offer = Offer();
        var appointment = Guid.NewGuid();
        var at = Now.AddMinutes(2);
        Assert.Equal("Pending", offer.Status);
        Assert.Equal(1, offer.Version);
        switch (status)
        {
            case "Claimed":
                offer.Claim(appointment, at);
                Assert.Equal(appointment, offer.AppointmentId);
                Assert.Equal(at, offer.ClaimedAtUtc);
                break;
            case "Declined":
                offer.Decline(at);
                Assert.Equal(at, offer.DeclinedAtUtc);
                break;
            case "Cancelled":
                offer.Cancel();
                break;
            case "Expired":
                offer.Expire(at);
                break;
        }
        Assert.Equal(status, offer.Status);
        Assert.Equal(status, offer.EffectiveStatus(Now.AddDays(1)));
        Assert.Throws<ConflictException>(() => offer.Claim(appointment, at));
        Assert.Throws<ConflictException>(() => offer.Decline(at));
        Assert.Throws<ConflictException>(() => offer.Expire(at));
        Assert.Throws<ConflictException>(offer.Cancel);
        Assert.Equal(2, offer.Version);
    }

    [Fact]
    public void Invalid_booking_or_missed_deadline_cannot_consume_the_offer()
    {
        var offer = Offer();
        Assert.Throws<DomainException>(() => offer.Claim(Guid.Empty, Now));
        Assert.Throws<DomainException>(() => offer.Decline(Now.AddSeconds(-1)));
        Assert.Throws<GoneException>(() => offer.Claim(Guid.NewGuid(), offer.ExpiresAtUtc.AddTicks(1)));
        Assert.Throws<GoneException>(() => offer.Decline(offer.ExpiresAtUtc.AddTicks(1)));
        Assert.Equal("Pending", offer.Status);
        Assert.Null(offer.AppointmentId);
        var capped = Offer(expiry: 120);
        Assert.Throws<GoneException>(() => capped.Claim(Guid.NewGuid(), capped.StartsAt));
    }

    [Fact]
    public void Delivery_outcome_is_independent_of_a_concurrent_claim_and_recorded_once()
    {
        var offer = Offer();
        Assert.Equal("NotAttempted", offer.EmailDeliveryStatus);
        offer.Claim(Guid.NewGuid(), Now);
        offer.MarkEmailSent(Now.AddMinutes(1));
        Assert.Equal("Claimed", offer.Status);
        Assert.Equal("Sent", offer.EmailDeliveryStatus);
        Assert.Equal(Now.AddMinutes(1), offer.EmailSentAtUtc);
        Assert.Equal(3, offer.Version);
        Assert.Throws<ConflictException>(offer.MarkEmailFailed);
        var missing = Offer();
        missing.MarkNoEmail();
        Assert.Equal("NoEmail", missing.EmailDeliveryStatus);
        Assert.Null(missing.EmailSentAtUtc);
        var failed = Offer();
        failed.MarkEmailFailed();
        Assert.Equal("Failed", failed.EmailDeliveryStatus);
        Assert.Null(failed.EmailSentAtUtc);
    }
}
