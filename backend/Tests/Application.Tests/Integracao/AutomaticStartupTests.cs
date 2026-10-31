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
    public async Task Development_migrates_but_never_creates_accounts_or_selects_a_clinic()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var before = await db.Users.CountAsync();
        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions { EnvironmentName = "Development" }
        );
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["ConnectionStrings:Clinic"] = fixture.Connection }
        );
        await DevelopmentStartup.ConfigureAsync(builder);
        await DevelopmentStartup.ConfigureAsync(builder);
        Assert.Null(builder.Configuration["Clinic:Id"]);
        Assert.Equal(before, await db.Users.CountAsync());
        Assert.Equal(fixture.Connection, builder.Configuration.GetConnectionString("Entitlements"));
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
