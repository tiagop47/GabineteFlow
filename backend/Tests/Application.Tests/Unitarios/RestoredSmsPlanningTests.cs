using GabineteFlow.Communications;
using Microsoft.Extensions.Configuration;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class RestoredSmsPlanningTests
{
    private static readonly DateTimeOffset LaterWindow = new(2101, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static bool Blocks(string hold, DateTimeOffset windowStart)
    {
        return RestoredSmsPlanning.Blocks(
            new ConfigurationBuilder()
                .AddInMemoryCollection(
                    new Dictionary<string, string?> { ["GF_SMS_RESTORE_BLOCK_THROUGH"] = hold }
                )
                .Build(),
            windowStart
        );
    }

    [Theory]
    [InlineData("2031-02-28T07:00:00Z")]
    [InlineData("2031-02-28T08:00:00+01:00")]
    [InlineData("2031-02-28T07:00:00.0000000+00:00")]
    public void Complete_restore_instant_holds_only_windows_up_to_it(string hold)
    {
        var instant = new DateTimeOffset(2031, 2, 28, 7, 0, 0, TimeSpan.Zero);

        Assert.True(Blocks(hold, instant));
        Assert.False(Blocks(hold, instant.AddSeconds(1)));
    }

    [Theory]
    [InlineData("07:00")]
    [InlineData("2031-02-28")]
    [InlineData("2031-02-28T07:00:00")]
    [InlineData("02/28/2031 07:00:00 +00:00")]
    [InlineData("invalid")]
    public void Incomplete_or_malformed_restore_instant_keeps_the_hold(string hold)
    {
        Assert.True(Blocks(hold, LaterWindow));
    }
}
