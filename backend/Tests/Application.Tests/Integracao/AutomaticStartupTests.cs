using System.Text.Json;
using GabineteFlow.Api;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Application.Tests.Integracao;

public sealed class AutomaticStartupTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Development_reuses_clinic_and_creates_default_admin_without_setup_settings()
    {
        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions { EnvironmentName = "Development" }
        );
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["ConnectionStrings:Clinic"] = fixture.Connection }
        );
        await DevelopmentStartup.ConfigureAsync(builder);
        Assert.Equal(fixture.ClinicId.ToString(), builder.Configuration["Clinic:Id"]);
        builder.Configuration["Clinic:Id"] = "";
        await DevelopmentStartup.ConfigureAsync(builder);
        Assert.Equal(fixture.ClinicId.ToString(), builder.Configuration["Clinic:Id"]);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Users.ExecuteDeleteAsync();
        var path = Path.Combine(Path.GetTempPath(), "gabineteflow-startup-" + Guid.NewGuid().ToString("N"));
        try
        {
            var calls = 0;
            string Generate()
            {
                Interlocked.Increment(ref calls);
                return DevelopmentStartup.SaveInitialPassword(path, "admin");
            }
            await Task.WhenAll(
                Enumerable
                    .Range(0, 3)
                    .Select(_ =>
                        Setup.BootstrapAsync(
                            fixture.Factory.Services,
                            builder.Configuration,
                            fixture.ClinicId,
                            true,
                            Generate
                        )
                    )
            );
            Assert.Equal(1, calls);
            var json = JsonDocument.Parse(
                await File.ReadAllTextAsync(Path.Combine(path, ".local", "initial-admin.json"))
            );
            var manager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var user = (await manager.FindByNameAsync("admin"))!;
            Assert.True(
                await manager.CheckPasswordAsync(user, json.RootElement.GetProperty("password").GetString()!)
            );
            Assert.True(await manager.IsInRoleAsync(user, "Admin"));
            await Setup.BootstrapAsync(
                fixture.Factory.Services,
                builder.Configuration,
                fixture.ClinicId,
                true,
                Generate
            );
            Assert.Equal(1, calls);
        }
        finally
        {
            if (Directory.Exists(path))
                Directory.Delete(path, true);
        }
    }

    [Fact]
    public async Task Production_does_not_generate_configuration_or_initialize_database()
    {
        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions { EnvironmentName = "Production" }
        );
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["Setup:InitializeOnStart"] = "true" }
        );
        await DevelopmentStartup.ConfigureAsync(builder);
        Assert.Null(builder.Configuration["Clinic:Id"]);
        Assert.Null(builder.Configuration.GetConnectionString("Clinic"));
    }
}
