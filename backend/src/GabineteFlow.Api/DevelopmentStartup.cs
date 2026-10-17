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
        environment.IsDevelopment() && !config.GetValue<bool>("Tenancy:Enabled")
        && config.GetValue<bool?>("Setup:InitializeOnStart") != false;

    public static async Task ConfigureAsync(WebApplicationBuilder builder)
    {
        var config = builder.Configuration;
        if (!Enabled(builder.Environment, config))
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
                    ?["POSTGRES_PASSWORD=".Length..]
                    ?.Trim()
                    .Trim('"', '\'');
            if (string.IsNullOrWhiteSpace(password))
                throw new InvalidOperationException(
                    "Preencha POSTGRES_PASSWORD no .env da raiz e execute docker compose up -d --wait."
                );
            config["ConnectionStrings:Clinic"] = new NpgsqlConnectionStringBuilder
            {
                Host = "localhost",
                Port = 55432,
                Database = "gabineteflow",
                Username = "gabineteflow",
                Password = password,
            }.ConnectionString;
        }

        await using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(config.GetConnectionString("Clinic"))
                .Options
        );
        await db.Database.MigrateAsync();
        if (!string.IsNullOrWhiteSpace(config["Clinic:Id"]))
            return;
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(714290031)");
        var clinics = await db.Clinics.Take(2)
            .ToListAsync();
        if (clinics.Count > 1)
            throw new InvalidOperationException(
                "Existem varios gabinetes. Configure Clinic:Id explicitamente."
            );
        var clinic = clinics.SingleOrDefault();
        if (clinic is null)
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
