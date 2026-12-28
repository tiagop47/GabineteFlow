using GabineteFlow.Admin.Api.Controllers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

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
                paramType.Namespace?.Contains(".Persistence", StringComparison.Ordinal) == true,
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
                continue;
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
                Assert.DoesNotContain(dependency, code, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Core_admin_application_services_do_not_depend_on_EntityFrameworkCore()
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
        foreach (
            var file in new[]
            {
                "AdminApplicationService.cs",
                "AdminReadService.cs",
                "SubscriptionAdminService.cs",
                "IntegrationAdminService.cs",
                "IntegrationAdminService.Resend.cs",
                "IntegrationAdminService.USendit.cs",
                "IntegrationAdminService.Xd.cs",
                "EstablishmentAccessService.cs",
            }
        )
        {
            var code = File.ReadAllText(Path.Combine(servicesDir, file));
            Assert.DoesNotContain("Microsoft.EntityFrameworkCore", code, StringComparison.Ordinal);
            Assert.DoesNotContain("AdminDbContext", code, StringComparison.Ordinal);
            Assert.DoesNotContain("MySqlConnector", code, StringComparison.Ordinal);
        }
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

        var hostingRefs = typeof(GabineteFlow.Hosting.HostingDefaults)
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
            if (File.Exists(Path.Combine(dir.FullName, "GabineteFlow.slnx")))
                return dir.FullName;
        throw new InvalidOperationException("Raiz do repositório não encontrada.");
    }
}
