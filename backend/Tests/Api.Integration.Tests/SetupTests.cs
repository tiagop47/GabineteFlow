using GabineteFlow.Api;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class SetupTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task First_admin_is_atomic_concurrent_safe_and_never_resets_existing_accounts()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Users.ExecuteDeleteAsync();
        var settings = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Setup:Username"] = "firstadmin",
                    ["Setup:Password"] = "weak",
                    ["Setup:Role"] = "Reception",
                }
            )
            .Build();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Setup.BootstrapAsync(fixture.Factory.Services, settings, fixture.ClinicId, true)
        );
        Assert.False(await db.Users.AnyAsync());
        settings["Setup:Password"] = fixture.Password;
        await Task.WhenAll(
            Enumerable
                .Range(0, 3)
                .Select(_ => Setup.BootstrapAsync(fixture.Factory.Services, settings, fixture.ClinicId, true))
        );
        Assert.Equal(1, await db.Users.CountAsync());
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var admin = (await manager.FindByNameAsync("firstadmin"))!;
        Assert.True(await manager.IsInRoleAsync(admin, "Admin"));
        var hash = admin.PasswordHash;
        settings["Setup:Password"] = "Different!Password123";
        await Setup.BootstrapAsync(fixture.Factory.Services, settings, fixture.ClinicId, true);
        settings["Setup:Username"] = "unwantedadmin";
        await Setup.BootstrapAsync(fixture.Factory.Services, settings, fixture.ClinicId, true);
        Assert.Equal(1, await db.Users.CountAsync());
        Assert.Equal(hash, await db.Users.AsNoTracking().Select(u => u.PasswordHash).SingleAsync());
    }
}
