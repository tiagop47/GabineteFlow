using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Hosting;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Api;

public static class DevelopmentStartup
{
    public static async Task ConfigureAsync(WebApplicationBuilder builder)
    {
        if (!builder.Environment.IsDevelopment())
        {
            return;
        }

        var config = builder.Configuration;
        if (string.IsNullOrWhiteSpace(config.GetConnectionString("Clinic")))
        {
            config["ConnectionStrings:Clinic"] = HostingDefaults.LocalDevelopmentConnectionString(
                builder.Environment.ContentRootPath
            );
        }

        var connection = config.GetConnectionString("Clinic");
        config["ConnectionStrings:Entitlements"] ??= connection;
        config["ConnectionStrings:Admin"] ??= connection;
        if (
            connection?.Contains("unused", StringComparison.OrdinalIgnoreCase) == true
            || config.GetValue<bool?>("Setup:InitializeOnStart") == false
        )
        {
            return;
        }

        await using var operational = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options
        );
        await operational.Database.MigrateAsync();
        await using var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>()
                .UseNpgsql(config.GetConnectionString("Admin"))
                .Options
        );
        await admin.Database.MigrateAsync();
    }
}
