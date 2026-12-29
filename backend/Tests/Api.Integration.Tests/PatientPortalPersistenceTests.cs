using GabineteFlow.Application.Abstractions;
using GabineteFlow.Infrastructure;
using GabineteFlow.Tests.Integration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class PatientPortalPersistenceTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Links_are_scoped_expire_and_create_an_account_once_even_with_concurrent_redemption()
    {
        var clock = new PortalClock();
        using var factory = fixture.Factory.WithWebHostBuilder(builder =>
            builder
                .UseSetting("Communications:RecipientHashKey", Guid.NewGuid().ToString("N"))
                .ConfigureTestServices(services => services.AddSingleton<TimeProvider>(clock))
        );

        async Task<T> InScope<T>(Func<IPatientPortalIdentity, Task<T>> command)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            return await command(scope.ServiceProvider.GetRequiredService<IPatientPortalIdentity>());
        }

        const string email = "pessoa@example.invalid";
        var clinicId = fixture.ClinicId;
        var old = Guid.NewGuid().ToString("N");
        Assert.True(await InScope(x => x.IssueLinkAsync(clinicId, email, old, default)));
        Assert.False(
            await InScope(x => x.IssueLinkAsync(clinicId, email.ToUpperInvariant(), "duplicate", default))
        );
        Assert.Null(await InScope(x => x.RedeemLinkAsync(Guid.NewGuid(), old, default)));
        clock.Advance(TimeSpan.FromMinutes(15));
        Assert.Null(await InScope(x => x.RedeemLinkAsync(clinicId, old, default)));

        var current = Guid.NewGuid().ToString("N");
        Assert.True(await InScope(x => x.IssueLinkAsync(clinicId, email, current, default)));
        clock.Advance(TimeSpan.FromMinutes(1));
        // A replacement can fail after issuance, before it reaches the mailbox.
        Assert.True(await InScope(x => x.IssueLinkAsync(clinicId, email, "undelivered", default)));
        var redeemed = await Task.WhenAll(
            InScope(x => x.RedeemLinkAsync(clinicId, current, default)),
            InScope(x => x.RedeemLinkAsync(clinicId, current, default))
        );
        var account = Assert.Single(redeemed.OfType<PatientPortalCredential>());
        Assert.Null(await InScope(x => x.RedeemLinkAsync(clinicId, current, default)));
        Assert.True(await InScope(x => x.IsCurrentAsync(clinicId, account.UserId, account.SecurityStamp)));
        Assert.False(
            await InScope(x => x.IsCurrentAsync(Guid.NewGuid(), account.UserId, account.SecurityStamp))
        );

        await using var inspection = factory.Services.CreateAsyncScope();
        var services = inspection.ServiceProvider;
        var user = await services
            .GetRequiredService<ApplicationDbContext>()
            .Users.SingleAsync(x => x.Id == account.UserId);
        Assert.Null(user.Email);
        Assert.Null(user.PasswordHash);
        Assert.Equal(
            new[] { IPatientPortalIdentity.Role },
            await services.GetRequiredService<UserManager<AppUser>>().GetRolesAsync(user)
        );

        clock.Advance(TimeSpan.FromMinutes(1));
        var next = Guid.NewGuid().ToString("N");
        Assert.True(await InScope(x => x.IssueLinkAsync(clinicId, email.ToUpperInvariant(), next, default)));
        var distinct = await InScope(x => x.RedeemLinkAsync(clinicId, next, default));
        Assert.NotNull(distinct);
        Assert.NotEqual(account.UserId, distinct.UserId);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(
            await InScope(x => x.IssueLinkAsync(clinicId, "pessoa@EXAMPLE.INVALID", "domain", default))
        );
        Assert.Equal(account, await InScope(x => x.RedeemLinkAsync(clinicId, "domain", default)));
    }

    private sealed class PortalClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow()
        {
            return now;
        }

        public void Advance(TimeSpan interval)
        {
            now += interval;
        }
    }
}
