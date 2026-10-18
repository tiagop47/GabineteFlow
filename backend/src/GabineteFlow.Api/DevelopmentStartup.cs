using System.Security.Cryptography;
using System.Text.Json;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Api;

public static class DevelopmentStartup
{
    public static bool Enabled(IHostEnvironment environment, IConfiguration config) =>
        environment.IsDevelopment()
        && !config.GetValue<bool>("Tenancy:Enabled")
        && config.GetValue<bool?>("Setup:InitializeOnStart") != false;

    public static async Task ConfigureAsync(WebApplicationBuilder builder)
    {
        var config = builder.Configuration;
        if (!builder.Environment.IsDevelopment())
            return;

        if (string.IsNullOrWhiteSpace(config.GetConnectionString("Clinic")))
        {
            var root = new DirectoryInfo(builder.Environment.ContentRootPath);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "compose.yaml")))
                root = root.Parent;
            var envFile = root is null ? null : Path.Combine(root.FullName, ".env");
            var password = Environment.GetEnvironmentVariable("POSTGRES_PASSWORD");
            if (string.IsNullOrWhiteSpace(password) && envFile is not null && File.Exists(envFile))
                password = File.ReadLines(envFile)
                    .Select(line => line.Trim())
                    .FirstOrDefault(line => line.StartsWith("POSTGRES_PASSWORD=", StringComparison.Ordinal))
                    ?["POSTGRES_PASSWORD=".Length..]?.Trim()
                    .Trim('"', '\'');
            if (string.IsNullOrWhiteSpace(password))
                password = "password123";

            config["ConnectionStrings:Clinic"] = new NpgsqlConnectionStringBuilder
            {
                Host = "localhost",
                Port = 55432,
                Database = "gabineteflow",
                Username = "gabineteflow",
                Password = password,
            }.ConnectionString;
        }

        var clinicConn = config.GetConnectionString("Clinic");

        if (
            clinicConn?.Contains("unused", StringComparison.OrdinalIgnoreCase) == true
            || config.GetValue<bool?>("Setup:InitializeOnStart") == false
        )
        {
            return;
        }

        config["ConnectionStrings:Entitlements"] ??= clinicConn;
        config["ConnectionStrings:Admin"] ??= clinicConn;

        await using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(clinicConn).Options
        );

        // Ownership is provisioned explicitly. Never infer a company from the first
        // organization, overwrite an existing mapping or create tenants at startup.
        // Legacy patient migrations intentionally reject missing ownership mappings.
        await db.Database.MigrateAsync();

        if (config.GetValue<bool>("Tenancy:Enabled"))
            return;

        if (!string.IsNullOrWhiteSpace(config["Clinic:Id"]))
            return;

        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(714290031)");
        var clinics = await db.Clinics.ToListAsync();
        Clinic? clinic = null;
        if (clinics.Count > 0)
        {
            clinic =
                clinics.FirstOrDefault(c => c.Name == (config["Clinic:Name"] ?? "Gabinete local"))
                ?? clinics[0];
        }
        else
        {
            clinic = new(
                Guid.NewGuid(),
                config["Clinic:Name"] ?? "Gabinete local",
                config["Clinic:TimeZone"] ?? "Europe/Lisbon"
            );
            _ = TimeZoneInfo.FindSystemTimeZoneById(clinic.TimeZone);
            db.Clinics.Add(clinic);
            await db.SaveChangesAsync();
        }

        config["Clinic:Id"] = clinic.Id.ToString();
        await transaction.CommitAsync();
    }

    public static string SaveInitialPassword(string contentRoot, string username)
    {
        var password = "Gf!" + Convert.ToHexString(RandomNumberGenerator.GetBytes(18)) + "a9";
        var directory = Path.Combine(contentRoot, ".local");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "initial-admin.json");
        File.WriteAllText(
            path,
            JsonSerializer.Serialize(
                new { username, password },
                new JsonSerializerOptions { WriteIndented = true }
            )
        );
        return password;
    }
}
