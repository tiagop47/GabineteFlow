using GabineteFlow.Admin.Api;
using GabineteFlow.Admin.Api.Controllers;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class AdminControllerArchitectureTests
{
    [Fact]
    public void Controllers_pages_and_view_components_do_not_receive_repositories_or_persistence_implementations()
    {
        var webEntrypoints = typeof(AdminControllerBase)
            .Assembly.GetTypes()
            .Where(t =>
                !t.IsAbstract
                && (
                    typeof(ControllerBase).IsAssignableFrom(t)
                    || typeof(PageModel).IsAssignableFrom(t)
                    || typeof(ViewComponent).IsAssignableFrom(t)
                )
            );
        foreach (var type in webEntrypoints)
        foreach (var parameter in type.GetConstructors().SelectMany(x => x.GetParameters()))
        {
            var paramType = parameter.ParameterType;
            Assert.False(
                paramType.Name.Contains("Repository", StringComparison.Ordinal),
                $"{type.FullName}: {paramType.Name}"
            );
            Assert.False(
                paramType.Namespace?.Contains(".Persistence", StringComparison.Ordinal) ?? false,
                $"{type.FullName}: {paramType.Name}"
            );
            Assert.False(
                paramType.Name.EndsWith("DbContext", StringComparison.Ordinal),
                $"{type.FullName}: {paramType.Name}"
            );
        }
    }

    [Fact]
    public void Persistence_dependencies_are_confined_to_admin_composition_root()
    {
        var root = FindRoot();
        var adminApi = Path.Combine(root, "backend", "src", "Hosts", "GabineteFlow.Admin.Api");
        var composition = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "AdminDependencyInjection.cs",
            "AdminDevelopmentStartup.cs",
        };
        foreach (
            var path in Directory
                .EnumerateFiles(adminApi, "*.cs", SearchOption.AllDirectories)
                .Where(path =>
                    !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                    && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                )
        )
        {
            if (composition.Contains(Path.GetRelativePath(adminApi, path)))
            {
                continue;
            }

            var code = File.ReadAllText(path);
            foreach (
                var dependency in new[]
                {
                    "GabineteFlow.Admin.Core.Persistence",
                    "Microsoft.EntityFrameworkCore",
                    "AdminDbContext",
                    "IAdminRepository",
                }
            )
            {
                Assert.DoesNotContain(dependency, code, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void New_admin_services_do_not_introduce_persistence_dependencies()
    {
        var root = FindRoot();
        var servicesDir = Path.Combine(
            root,
            "backend",
            "src",
            "Modules",
            "Admin",
            "GabineteFlow.Admin.Core",
            "Services"
        );
        // Record existing persistence users so every new file (including partials) is checked.
        // Removing a dependency also requires removing its exception.
        var existing = new[]
        {
            "BackupAdministrationService.cs",
            "ClinicAccountService.cs",
            "InstallationProvisioningService.cs",
            "IntegrationSecretUpgradeService.cs",
            "OrganizationLeaderAdministrationService.cs",
            "PlatformErrorRetentionService.cs",
            "PlatformErrorService.cs",
        };
        var persistenceUsers = new List<string>();
        foreach (var path in Directory.EnumerateFiles(servicesDir, "*.cs", SearchOption.AllDirectories))
        {
            var code = File.ReadAllText(path);
            var file = Path.GetRelativePath(servicesDir, path);
            Assert.False(code.Contains("MySqlConnector", StringComparison.Ordinal), file);
            if (
                code.Contains("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
                || code.Contains("AdminDbContext", StringComparison.Ordinal)
            )
            {
                persistenceUsers.Add(file);
            }
        }

        Assert.Equal(existing, persistenceUsers.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Migrated_admin_services_do_not_inject_the_composite_repository()
    {
        foreach (var service in new[] { typeof(SubscriptionAdminService), typeof(IntegrationAdminService) })
        foreach (var parameter in service.GetConstructors().SelectMany(x => x.GetParameters()))
        {
            Assert.NotEqual(typeof(IAdminRepository), parameter.ParameterType);
        }
    }

    [Fact]
    public void Admin_repository_aliases_resolve_to_one_scoped_instance_and_application_service_via_di()
    {
        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions { EnvironmentName = "Development" }
        );
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:Admin"] = "Host=unused;Database=unused;Username=unused;Password=unused",
                ["IntegrationSecrets:Path"] = Path.Combine(
                    Path.GetTempPath(),
                    $"gf-admin-secrets-{Guid.NewGuid():N}"
                ),
            }
        );
        builder.AddAdminDatabase();
        builder.AddDomainAndApplicationServices();
        using var provider = builder.Services.BuildServiceProvider();

        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var repository = sp.GetRequiredService<IAdminRepository>();
        Assert.Same(repository, sp.GetRequiredService<IAdminOrganizationRepository>());
        Assert.Same(repository, sp.GetRequiredService<IAdminSubscriptionRepository>());
        Assert.Same(repository, sp.GetRequiredService<IAdminAuthorizationRepository>());
        Assert.Same(repository, sp.GetRequiredService<IAdminAuditRepository>());
        Assert.Same(repository, sp.GetRequiredService<IAdminIntegrationRepository>());
        Assert.Same(repository, sp.GetRequiredService<IAdminTelemetryRepository>());
        Assert.Same(repository, sp.GetRequiredService<IAdminTransactionRunner>());
        Assert.NotNull(sp.GetRequiredService<AdminApplicationService>());

        using var otherScope = provider.CreateScope();
        Assert.NotSame(repository, otherScope.ServiceProvider.GetRequiredService<IAdminRepository>());
    }

    [Fact]
    public void AddAdminDependencies_reuses_fallback_connection_string_and_production_fails_fast_without_one()
    {
        var secretsPath = Path.Combine(Path.GetTempPath(), $"gf-admin-secrets-{Guid.NewGuid():N}");
        try
        {
            const string fallbackConnection =
                "Host=127.0.0.1;Port=55432;Database=unused;Username=unused;Password=unused";
            var fallbackBuilder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder(
                new Microsoft.AspNetCore.Builder.WebApplicationOptions { EnvironmentName = "Development" }
            );
            fallbackBuilder.Configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Admin"] = null,
                    ["ConnectionStrings:DefaultConnection"] = fallbackConnection,
                    ["IntegrationSecrets:Path"] = secretsPath,
                }
            );
            fallbackBuilder.AddAdminDependencies();
            using var provider = fallbackBuilder.Services.BuildServiceProvider();
            using var scope = provider.CreateScope();
            var adminDb = scope.ServiceProvider.GetRequiredService<AdminDbContext>();
            Assert.Contains(fallbackConnection, adminDb.Database.GetConnectionString());
        }
        finally
        {
            if (Directory.Exists(secretsPath))
            {
                Directory.Delete(secretsPath, recursive: true);
            }
        }

        var prodBuilder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder(
            new Microsoft.AspNetCore.Builder.WebApplicationOptions { EnvironmentName = "Production" }
        );
        prodBuilder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:Admin"] = null,
                ["ConnectionStrings:DefaultConnection"] = null,
                ["ConnectionStrings:Clinic"] = null,
                ["Postgres:ConnectionString"] = null,
            }
        );
        Assert.Throws<InvalidOperationException>(() => prodBuilder.AddAdminDatabase());
    }

    [Fact]
    public void Admin_domain_and_hosting_respect_strict_dependency_boundaries()
    {
        var adminDomainRefs = typeof(GabineteFlow.Admin.Domain.Entities.Organization)
            .Assembly.GetReferencedAssemblies()
            .Select(x => x.Name!)
            .Where(name =>
                name.StartsWith("GabineteFlow", StringComparison.Ordinal)
                || name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
                || name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal)
                || name.StartsWith("Npgsql", StringComparison.Ordinal)
            )
            .ToArray();
        Assert.Empty(adminDomainRefs);

        var hostingRefs = typeof(Hosting.HostingDefaults)
            .Assembly.GetReferencedAssemblies()
            .Select(x => x.Name!)
            .Where(name =>
                name.StartsWith("Npgsql", StringComparison.Ordinal)
                || name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
            )
            .ToArray();
        Assert.Empty(hostingRefs);
    }

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "GabineteFlow.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Raiz do repositório não encontrada.");
    }
}
