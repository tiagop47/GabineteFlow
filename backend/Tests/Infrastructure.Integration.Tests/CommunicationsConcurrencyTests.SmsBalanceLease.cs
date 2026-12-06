using GabineteFlow.Communications;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class CommunicationsConcurrencyTests
{
    [PostgresFact]
    public async Task SmsBalance_persists_attempt_before_http_and_fences_results_from_expired_workers()
    {
        var company = Guid.NewGuid();
        var now = new DateTimeOffset(2031, 6, 1, 10, 0, 0, TimeSpan.Zero);
        var clock = new StaticClock(now);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var staleReader = new ControllableSmsGateway
        {
            OnReadBalanceAsync = async ct =>
            {
                started.SetResult();
                await release.Task.WaitAsync(ct);
                return (42, null);
            },
        };
        await using var firstHost = CreateBalanceHost(staleReader, clock);
        await using var nextHost = CreateBalanceHost(new ControllableSmsGateway(), clock);
        var first = firstHost.Services.GetRequiredService<SmsBalanceRefresh>();
        var next = nextHost.Services.GetRequiredService<SmsBalanceRefresh>();
        var stalled = first.RefreshAsync(company, default);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await using var scope = nextHost.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var persisted = await db.Set<SmsBalanceReading>()
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.OrganizationId == company);
            Assert.NotNull(persisted);
            Assert.Equal(now, persisted.CheckedAt);
            Assert.True(persisted.InFlightUntil > now);
            Assert.Null(persisted.Credits);

            clock.Set(now.AddSeconds(119));
            Assert.True((await next.RefreshAsync(company, default)).Deferred);
            clock.Set(now.AddMinutes(2));
            Assert.Equal(10, (await next.RefreshAsync(company, default)).Balance.SmsCreditsAvailable);
        }
        finally
        {
            release.TrySetResult();
            await stalled;
        }

        Assert.Equal(10, (await stalled).Balance.SmsCreditsAvailable);
        Assert.Equal(10, (await next.RefreshAsync(company, default)).Balance.SmsCreditsAvailable);
    }
}
