using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Safety;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class CommunicationRecipientNormalizationTests
{
    [Theory]
    [InlineData("sms", " +351 (912) 345-678 ", "+351912345678")]
    [InlineData("sms", "00351912345678", "+351912345678")]
    [InlineData("email", " Client+tag@Example.invalid ", "client+tag@example.invalid")]
    public void Equivalent_contacts_share_the_same_key(string channel, string input, string expected) =>
        Assert.Equal(expected, CommunicationRecipientGuard.NormalizeRecipient(channel, input));

    [Theory]
    [InlineData("sms", "912345678")]
    [InlineData("sms", "+351abc123456")]
    [InlineData("email", "Name <client@example.invalid>")]
    [InlineData("email", "not-an-email")]
    [InlineData("other", "+351912345678")]
    public void Ambiguous_or_invalid_contacts_fail_closed(string channel, string input) =>
        Assert.Throws<ArgumentException>(() =>
            CommunicationRecipientGuard.NormalizeRecipient(channel, input)
        );

    [Fact]
    public async Task Missing_stable_hash_secret_blocks_before_any_database_connection()
    {
        var options = new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql("Host=unused").Options;
        var guard = new CommunicationRecipientGuard(options, new ConfigurationBuilder().Build());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            guard.TryReserveAsync(Guid.NewGuid(), "sms", "+351912345678", "event", null, default)
        );
    }
}
