using System.Security.Claims;
using GabineteFlow.Admin.Api.Security;
using GabineteFlow.Admin.Core.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Admin.Tests.Http;

public sealed class PlatformAdministratorTests(AdminApiFixture fixture) : IClassFixture<AdminApiFixture>
{
    private const string Password = "InitialPassword123!";

    private AdminDbContext Context() =>
        new(new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.DatabaseConnection).Options);

    private async Task<PlatformAdministrator> AccountAsync()
    {
        var username = "platform-" + Guid.NewGuid().ToString("N");
        var account = new PlatformAdministrator
        {
            Username = username,
            NormalizedUsername = username.ToUpperInvariant(),
            PasswordHash = new PasswordHasher<string>().HashPassword(username, Password),
        };
        await using var db = Context();
        db.Add(account);
        await db.SaveChangesAsync();
        return account;
    }

    [Fact]
    public async Task Database_account_authenticates_without_configuration_or_hardcoded_password()
    {
        var account = await AccountAsync();
        await using var db = Context();
        var credentials = new PlatformOwnerCredentials(db, TimeProvider.System);
        Assert.Null(await credentials.AuthenticateAsync(account.Username, "tiago"));
        var result = await credentials.AuthenticateAsync(
            " " + account.Username.ToUpperInvariant() + " ",
            Password
        );
        Assert.Equal(account.Id, result?.Id);
        Assert.Equal(0, result!.AccessFailedCount);
        Assert.NotNull(result.LastLoginAt);
        Assert.Equal(2, await db.CommercialAuditEntries.CountAsync(x => x.TargetId == account.Id));
    }

    [Fact]
    public async Task Concurrent_failures_lock_account_and_correct_password_cannot_bypass_lockout()
    {
        var account = await AccountAsync();
        await Task.WhenAll(
            Enumerable
                .Range(0, 5)
                .Select(async _ =>
                {
                    await using var db = Context();
                    Assert.Null(
                        await new PlatformOwnerCredentials(db, TimeProvider.System).AuthenticateAsync(
                            account.Username,
                            "wrong"
                        )
                    );
                })
        );
        await using var verify = Context();
        var stored = await verify.PlatformAdministrators.AsNoTracking().SingleAsync(x => x.Id == account.Id);
        Assert.True(stored.LockoutEnd > DateTimeOffset.UtcNow);
        Assert.Null(
            await new PlatformOwnerCredentials(verify, TimeProvider.System).AuthenticateAsync(
                account.Username,
                Password
            )
        );
        Assert.NotNull(
            await new PlatformOwnerCredentials(verify, new LaterClock()).AuthenticateAsync(
                account.Username,
                Password
            )
        );
    }

    [Fact]
    public async Task Cookie_is_invalidated_by_password_change_deactivation_and_old_config_identity()
    {
        var account = await AccountAsync();
        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, account.Id.ToString()),
                    new Claim("owner_stamp", PlatformOwnerCredentials.Stamp(account)),
                ],
                PlatformOwnerCredentials.Scheme
            )
        );
        await using var db = Context();
        var credentials = new PlatformOwnerCredentials(db, TimeProvider.System);
        Assert.True(await credentials.ValidateAsync(principal));
        var stored = await db.PlatformAdministrators.SingleAsync(x => x.Id == account.Id);
        stored.PasswordHash = new PasswordHasher<string>().HashPassword(
            account.Username,
            "ChangedPassword123!"
        );
        await db.SaveChangesAsync();
        Assert.False(await credentials.ValidateAsync(principal));
        ((ClaimsIdentity)principal.Identity!).RemoveClaim(principal.FindFirst("owner_stamp")!);
        ((ClaimsIdentity)principal.Identity!).AddClaim(
            new Claim("owner_stamp", PlatformOwnerCredentials.Stamp(stored))
        );
        Assert.True(await credentials.ValidateAsync(principal));
        stored.Active = false;
        await db.SaveChangesAsync();
        Assert.False(await credentials.ValidateAsync(principal));
        Assert.Null(await credentials.AuthenticateAsync(account.Username, "ChangedPassword123!"));
        Assert.False(
            await credentials.ValidateAsync(
                new ClaimsPrincipal(
                    new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, PlatformOwnerCredentials.OwnerId)],
                        PlatformOwnerCredentials.Scheme
                    )
                )
            )
        );
    }

    [Fact]
    public async Task Repeated_provisioning_preserves_existing_password_account_state_and_audit()
    {
        await using var db = Context();
        var original = await db
            .PlatformAdministrators.AsNoTracking()
            .SingleAsync(x => x.Username == AdminApiFixture.TestUsername);
        Assert.False(
            await new PlatformOwnerCredentials(db, TimeProvider.System).ProvisionAsync(
                "replacement",
                new PasswordHasher<string>().HashPassword("replacement", "OtherPassword123!")
            )
        );
        var current = await db.PlatformAdministrators.AsNoTracking().SingleAsync(x => x.Id == original.Id);
        Assert.Equal(original.PasswordHash, current.PasswordHash);
        Assert.Equal(original.SecurityStamp, current.SecurityStamp);
        Assert.Equal(original.Username, current.Username);
    }

    [Fact]
    public async Task Explicit_first_provisioning_stores_hash_and_audit_and_survives_new_context()
    {
        using var empty = new AdminApiFixture(false);
        await using (
            var db = new AdminDbContext(
                new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(empty.DatabaseConnection).Options
            )
        )
        {
            var credentials = new PlatformOwnerCredentials(db, TimeProvider.System);
            var hash = new PasswordHasher<string>().HashPassword("first", Password);
            Assert.True(await credentials.ProvisionAsync("first", hash));
            Assert.Equal(hash, (await db.PlatformAdministrators.SingleAsync()).PasswordHash);
            Assert.Equal("PlatformAdmin.Provisioned", (await db.CommercialAuditEntries.SingleAsync()).Action);
        }
        await using var reloaded = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(empty.DatabaseConnection).Options
        );
        Assert.NotNull(
            await new PlatformOwnerCredentials(reloaded, TimeProvider.System).AuthenticateAsync(
                "first",
                Password
            )
        );
    }

    private sealed class LaterClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddMinutes(16);
    }
}
