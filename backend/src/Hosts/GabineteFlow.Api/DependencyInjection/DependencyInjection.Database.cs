using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Api.Establishments;
using GabineteFlow.Api.Public;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Hosting;
using GabineteFlow.Infrastructure.Integrations;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Api;

public static partial class DependencyInjection
{
    /// <summary>
    ///     Planning a reminder reads the Admin account while the appointment transaction holds its own
    ///     connection. With one shared pool, as many saves as connections would all wait for a second one. Npgsql
    ///     pools by connection string, so another application name gives these short reads their own pool.
    /// </summary>
    public static string AdminReadPool(string connection)
    {
        return new NpgsqlConnectionStringBuilder(connection)
        {
            ApplicationName = "gabineteflow-admin-reads",
        }.ConnectionString;
    }

    public static void AddInstallationDatabase(this WebApplicationBuilder builder)
    {
        var adminDbConn =
            builder.Configuration.GetConnectionString("Admin")
            ?? builder.Configuration.GetConnectionString("Clinic")
            ?? builder.Configuration.GetConnectionString("DefaultConnection")
            ?? builder.Configuration["Postgres:ConnectionString"];

        if (!string.IsNullOrWhiteSpace(adminDbConn))
        {
            adminDbConn = AdminReadPool(adminDbConn);
            builder.Services.AddDbContext<AdminDbContext>(options => options.UseNpgsql(adminDbConn));
            builder.Services.AddScoped<IPlatformErrorService, PlatformErrorService>();
            builder.Services.AddScoped<IRequestErrorRecorder>(sp =>
                sp.GetRequiredService<IPlatformErrorService>()
            );
        }

        var accessConnection = builder.Configuration.GetConnectionString("Entitlements") ?? adminDbConn;
        if (string.IsNullOrWhiteSpace(accessConnection))
        {
            throw new InvalidOperationException("Configure ConnectionStrings__Clinic.");
        }

        builder.Services.AddScoped<IOrganizationModules>(sp => new DatabaseOrganizationModules(
            accessConnection,
            sp.GetRequiredService<TimeProvider>()
        ));
        builder.Services.AddScoped<DatabaseEstablishmentAccessService>(
            sp => new DatabaseEstablishmentAccessService(
                accessConnection,
                sp.GetRequiredService<TimeProvider>()
            )
        );
        builder.Services.AddScoped<IEstablishmentAccessService>(sp =>
            sp.GetRequiredService<DatabaseEstablishmentAccessService>()
        );
        builder.Services.AddScoped<IEstablishmentDirectory>(sp =>
            sp.GetRequiredService<DatabaseEstablishmentAccessService>()
        );
        builder.Services.AddScoped<IPublicStoreDirectory>(sp => new DatabasePublicStoreDirectory(
            accessConnection
        ));
        builder.Services.AddScoped<IXdIntegrationService, EstablishmentXdService>();
    }
}
