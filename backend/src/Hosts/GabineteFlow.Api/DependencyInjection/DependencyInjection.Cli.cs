using System.Reflection;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GabineteFlow.Api;

public static partial class DependencyInjection
{
    public static async Task<bool> ExecuteCliCommandsAsync(this WebApplication app, string[] args)
    {
        if (args.Contains("--seed-demo"))
        {
            throw new InvalidOperationException(
                "O comando --seed-demo foi removido. Não foram criados dados nem contas."
            );
        }

        if (args.Contains("--bootstrap") || args.Contains("--initialize"))
        {
            throw new InvalidOperationException("Configure a empresa e o lider no painel Admin.");
        }

        if (args.Contains("--quarantine-restored-sms"))
        {
            await QuarantineRestoredSmsAsync(app);
            return true;
        }

        if (args.Contains("--check-migrations"))
        {
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var known = db.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
            // The admin host shares __EFMigrationsHistory when both contexts use the same database.
            var adminMigrations = typeof(AdminDbContext)
                .Assembly.GetTypes()
                .Select(type => type.GetCustomAttribute<MigrationAttribute>()?.Id)
                .OfType<string>()
                .ToArray();
            known.UnionWith(adminMigrations);
            var applied = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
            if (applied.Any(migration => !known.Contains(migration)))
            {
                Console.WriteLine(
                    "Database contains migrations unknown to this application version. Update refused."
                );
                Environment.ExitCode = 3;
                return true;
            }

            var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
            pending.AddRange(adminMigrations.Except(applied));
            Console.WriteLine(
                pending.Count == 0 ? "Database schema is current." : $"Pending migrations: {pending.Count}."
            );
            Environment.ExitCode = pending.Count == 0 ? 0 : 2;
            return true;
        }

        if (args.Contains("--migrate"))
        {
            await using var scope = app.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.MigrateAsync();
            return true;
        }

        return false;
    }

    private static async Task QuarantineRestoredSmsAsync(WebApplication app)
    {
        if (
            !string.Equals(
                app.Configuration["GF_DELIVERY_OVERRIDE"],
                "Off",
                StringComparison.OrdinalIgnoreCase
            )
        )
        {
            throw new InvalidOperationException(
                "Suspenda os envios antes de pôr os SMS restaurados em quarentena."
            );
        }

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var companies = await db.Set<ClinicOrganization>()
            .Select(x => x.OrganizationId)
            .Distinct()
            .Take(2)
            .ToListAsync();
        if (companies.Count > 1)
        {
            throw new InvalidOperationException(
                "A instalação contém mais de uma empresa. Quarentena recusada."
            );
        }

        var quarantined =
            companies.Count == 0
                ? 0
                : await RestoredSmsQuarantine.ApplyAsync(db, companies[0], CancellationToken.None);
        Console.WriteLine($"SMS restaurados em quarentena: {quarantined}");
    }
}
