using GabineteFlow.Communications;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class CommunicationRecipientNormalizationTests
{
    [Theory]
    [InlineData("sms", " +351 (912) 345-678 ", "+351912345678")]
    [InlineData("sms", "00351912345678", "+351912345678")]
    [InlineData("email", " Client+tag@Example.invalid ", "client+tag@example.invalid")]
    public void Equivalent_contacts_share_the_same_key(string channel, string input, string expected)
    {
        Assert.Equal(expected, RecipientGuard.NormalizeRecipient(channel, input));
    }

    [Theory]
    [InlineData("sms", "912345678")]
    [InlineData("sms", "+351abc123456")]
    [InlineData("email", "Name <client@example.invalid>")]
    [InlineData("email", "not-an-email")]
    [InlineData("other", "+351912345678")]
    public void Ambiguous_or_invalid_contacts_fail_closed(string channel, string input)
    {
        Assert.Throws<ArgumentException>(() => RecipientGuard.NormalizeRecipient(channel, input));
    }

    [Fact]
    public async Task Missing_stable_hash_secret_blocks_before_any_database_connection()
    {
        await using var unused = NpgsqlDataSource.Create("Host=unused");
        var guard = new RecipientGuard(unused, new ConfigurationBuilder().Build());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            guard.TryReserveAsync(Guid.NewGuid(), "sms", "+351912345678", "event", null, default)
        );
    }
}
