using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Api;
using GabineteFlow.Api.Tenancy;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Application.Tests.Integracao;

public sealed class BackfillIsolationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Legacy_backfill_grants_only_the_users_own_clinic_and_is_repeatable()
    {
        var otherClinic = Guid.NewGuid();
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Clinics.Add(new(otherClinic, "Other organization"));
        await db.SaveChangesAsync();
        var settings = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Setup:Username"] = "other-admin",
                    ["Setup:Password"] = fixture.Password,
                }
            )
            .Build();
        await Setup.BootstrapAsync(fixture.Factory.Services, settings, otherClinic);
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var originalAdmin = (await users.FindByNameAsync("admin"))!;
        var foreignAdmin = (await users.FindByNameAsync("other-admin"))!;

        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "compose.yaml")))
            root = root.Parent;
        Assert.NotNull(root);
        var script = await File.ReadAllTextAsync(
            Path.Combine(root.FullName, "deploy", "vps", "admin-schema-and-backfill.sql")
        );
        await db.Database.ExecuteSqlRawAsync(script);
        await db.Database.ExecuteSqlRawAsync(script);

        await using var adminDb = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        var accesses = await adminDb.EstablishmentAccesses.AsNoTracking().ToListAsync();
        Assert.Equal(
            fixture.ClinicId,
            Assert.Single(accesses, x => x.UserId == originalAdmin.Id).EstablishmentId
        );
        Assert.Equal(otherClinic, Assert.Single(accesses, x => x.UserId == foreignAdmin.Id).EstablishmentId);
        Assert.Equal(3, accesses.Count); // Existing admin + reception, plus the other clinic's admin.
        var provider = new DatabaseTenantEntitlementService(fixture.Connection, TimeProvider.System);
        Assert.Equal(
            TenantResolutionStatus.Forbidden,
            (await provider.ResolveContextAsync(originalAdmin.Id, otherClinic, default)).Status
        );
        Assert.Equal(
            TenantResolutionStatus.Forbidden,
            (await provider.ResolveContextAsync(foreignAdmin.Id, fixture.ClinicId, default)).Status
        );
    }
}
