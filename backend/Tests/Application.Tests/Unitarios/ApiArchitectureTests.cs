using System.Reflection;
using System.Text.RegularExpressions;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed partial class ApiArchitectureTests
{
    [Fact]
    public void Controllers_do_not_inject_repositories_database_contexts_or_infrastructure_implementations()
    {
        var controllers = typeof(Program)
            .Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(ControllerBase).IsAssignableFrom(t));
        foreach (var controller in controllers)
        {
            // MVC can infer service binding even when an action parameter has no [FromServices].
            var declaredTypes = controller
                .GetConstructors()
                .SelectMany(x => x.GetParameters())
                .Select(x => x.ParameterType)
                .Concat(
                    controller
                        .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                        .Where(method =>
                            !method.IsSpecialName
                            && !method.IsGenericMethod
                            && method.GetBaseDefinition().DeclaringType != typeof(object)
                            && !method.IsDefined(typeof(NonActionAttribute), inherit: true)
                        )
                        .SelectMany(method => method.GetParameters())
                        .Select(x => x.ParameterType)
                )
                .Concat(
                    controller
                        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                        .Where(property => property.IsDefined(typeof(FromServicesAttribute), inherit: true))
                        .Select(property => property.PropertyType)
                );
            foreach (var declaredType in declaredTypes)
            foreach (var type in ServiceAndElementTypes(declaredType))
            {
                Assert.False(
                    type.Name.Contains("Repository", StringComparison.Ordinal),
                    $"{controller.Name}: {type.Name}"
                );
                Assert.False(
                    type.Namespace?.StartsWith("GabineteFlow.Infrastructure", StringComparison.Ordinal)
                        ?? false,
                    $"{controller.Name}: {type.Name}"
                );
                Assert.False(
                    type.Name.EndsWith("DbContext", StringComparison.Ordinal),
                    $"{controller.Name}: {type.Name}"
                );
                Assert.False(
                    type == typeof(GabineteFlow.Application.Services.ClinicApplication),
                    $"{controller.Name}: {type.Name}"
                );
                Assert.False(type == typeof(IClinicApplicationService), $"{controller.Name}: {type.Name}");
                Assert.False(type == typeof(IClinicRepository), $"{controller.Name}: {type.Name}");
            }
        }
    }

    [Fact]
    public void Application_services_do_not_inject_composite_repositories()
    {
        var services = typeof(GabineteFlow.Application.Services.OnlineBookingService)
            .Assembly.GetTypes()
            .Where(t =>
                t is { IsClass: true, IsPublic: true } && t.Namespace == "GabineteFlow.Application.Services"
            );
        foreach (var service in services)
        foreach (var parameter in service.GetConstructors().SelectMany(x => x.GetParameters()))
        {
            Assert.False(
                parameter.ParameterType == typeof(IOnlineBookingRepository),
                $"{service.Name}: {parameter.ParameterType.Name}"
            );
            Assert.False(
                parameter.ParameterType == typeof(IClinicRepository),
                $"{service.Name}: {parameter.ParameterType.Name}"
            );
        }
    }

    [Fact]
    public void OnlineBookingService_exposes_a_single_composition_constructor()
    {
        Assert.Single(typeof(GabineteFlow.Application.Services.OnlineBookingService).GetConstructors());
    }

    [Fact]
    public void Online_booking_repository_aliases_resolve_to_one_scoped_instance()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Clinic"] = "Host=unused;Database=unused;Username=unused",
                }
            )
            .Build();
        var services = new ServiceCollection();
        services.AddInfrastructureServices(configuration);
        using var provider = services.BuildServiceProvider();

        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var repository = sp.GetRequiredService<IOnlineBookingRepository>();
        Assert.Same(repository, sp.GetRequiredService<IOnlineBookingConfigurationRepository>());
        Assert.Same(repository, sp.GetRequiredService<IOnlineBookingPublicCatalogRepository>());
        Assert.Same(repository, sp.GetRequiredService<IOnlineBookingRequestsRepository>());
        Assert.Same(repository, sp.GetRequiredService<IOnlineBookingPortalRepository>());

        using var otherScope = provider.CreateScope();
        Assert.NotSame(repository, otherScope.ServiceProvider.GetRequiredService<IOnlineBookingRepository>());
    }

    [Fact]
    public void Database_dependencies_are_confined_to_the_api_composition_root()
    {
        var root = FindRoot();
        var api = Path.Combine(root, "backend", "src", "Hosts", "GabineteFlow.Api");
        var composition = new HashSet<string> { "DependencyInjection.cs", "DevelopmentStartup.cs" };
        foreach (
            var path in Directory
                .EnumerateFiles(api, "*.cs", SearchOption.AllDirectories)
                .Where(path =>
                    !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                    && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                )
        )
        {
            var relative = Path.GetRelativePath(api, path).Replace('\\', '/');
            if (
                composition.Contains(relative)
                || relative.StartsWith("DependencyInjection/", StringComparison.Ordinal)
            )
                continue;
            var code = File.ReadAllText(path);
            foreach (
                var dependency in new[]
                {
                    "GabineteFlow.Infrastructure",
                    "Microsoft.EntityFrameworkCore",
                    "GabineteFlow.Admin.Core.Persistence",
                    "GabineteFlow.Admin.Core.Hosting",
                    "using Npgsql",
                }
            )
                Assert.DoesNotContain(dependency, code, StringComparison.Ordinal);
        }
        Assert.DoesNotContain(
            typeof(ITeamAdministrationService).Assembly.GetReferencedAssemblies(),
            x => x.Name == "GabineteFlow.Infrastructure"
        );
    }

    [Fact]
    public void Core_layers_and_invoicing_respect_strict_dependency_boundaries()
    {
        var domainRefs = typeof(GabineteFlow.Domain.Rules)
            .Assembly.GetReferencedAssemblies()
            .Select(x => x.Name!)
            .ToArray();
        Assert.DoesNotContain(domainRefs, name => name.StartsWith("GabineteFlow", StringComparison.Ordinal));
        AssertNoForbiddenFrameworkReferences(domainRefs);

        var schedulingRefs = typeof(GabineteFlow.Scheduling.Services.AppointmentApplication)
            .Assembly.GetReferencedAssemblies()
            .Select(x => x.Name!)
            .ToArray();
        Assert.Equal(
            ["GabineteFlow.Domain"],
            schedulingRefs.Where(name => name.StartsWith("GabineteFlow", StringComparison.Ordinal))
        );
        AssertNoForbiddenFrameworkReferences(schedulingRefs);

        var applicationRefs = typeof(ITeamAdministrationService)
            .Assembly.GetReferencedAssemblies()
            .Select(x => x.Name!)
            .ToArray();
        var applicationProjectRefs = applicationRefs
            .Where(name => name.StartsWith("GabineteFlow", StringComparison.Ordinal))
            .Order()
            .ToArray();
        Assert.Equal(["GabineteFlow.Domain", "GabineteFlow.Scheduling"], applicationProjectRefs);
        AssertNoForbiddenFrameworkReferences(applicationRefs);

        var invoicingAssembly = typeof(GabineteFlow.Invoicing.InvoicingModule).Assembly;
        var invoicingRefs = invoicingAssembly.GetReferencedAssemblies().Select(x => x.Name!).ToArray();
        var invoicingProjectRefs = invoicingRefs
            .Where(name => name.StartsWith("GabineteFlow", StringComparison.Ordinal))
            .Order()
            .ToArray();
        Assert.Equal(["GabineteFlow.Domain", "GabineteFlow.Persistence.Postgres"], invoicingProjectRefs);
        Assert.DoesNotContain(
            invoicingRefs,
            name => name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(
            invoicingAssembly.GetExportedTypes(),
            type => type.Name == "SimulatedFiscalDocumentProvider"
        );

        var root = FindRoot();
        var infrastructureDir = Path.Combine(root, "backend", "src", "Core", "GabineteFlow.Infrastructure");
        var httpUsers = new List<string>();
        var clinicRepoUsers = new List<string>();
        var clinicAppUsers = new List<string>();
        foreach (
            var path in Directory
                .EnumerateFiles(infrastructureDir, "*.cs", SearchOption.AllDirectories)
                .Where(path =>
                    !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                    && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                )
        )
        {
            var code = File.ReadAllText(path);
            var relative = Path.GetRelativePath(infrastructureDir, path).Replace('\\', '/');
            if (
                code.Contains("Microsoft.AspNetCore.Http", StringComparison.Ordinal)
                || code.Contains("IHttpContextAccessor", StringComparison.Ordinal)
            )
                httpUsers.Add(relative);
            if (code.Contains("IClinicRepository", StringComparison.Ordinal))
                clinicRepoUsers.Add(relative);
            if (code.Contains("IClinicApplicationService", StringComparison.Ordinal))
                clinicAppUsers.Add(relative);
        }
        Assert.Equal(["Identity/AuthenticationService.cs"], httpUsers.Order(StringComparer.Ordinal));
        Assert.Equal(
            ["DependencyInjection.cs", "Repositories/ClinicRepository.cs"],
            clinicRepoUsers.Order(StringComparer.Ordinal)
        );
        Assert.Empty(clinicAppUsers);

        // API composition root and host code must not resolve IClinicRepository or fat IClinicApplicationService.
        var apiDir = Path.Combine(root, "backend", "src", "Hosts", "GabineteFlow.Api");
        const string applicationServices = "DependencyInjection/DependencyInjection.ApplicationServices.cs";
        var apiClinicAppUsers = new List<string>();
        var apiClinicAppImplUsers = new List<string>();
        foreach (
            var path in Directory
                .EnumerateFiles(apiDir, "*.cs", SearchOption.AllDirectories)
                .Where(path =>
                    !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                    && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                )
        )
        {
            var code = File.ReadAllText(path);
            var relative = Path.GetRelativePath(apiDir, path).Replace('\\', '/');
            Assert.DoesNotContain("IClinicRepository", code, StringComparison.Ordinal);
            Assert.DoesNotMatch(ClinicApplicationServiceLocator(), code);
            if (relative != applicationServices)
                Assert.DoesNotMatch(ClinicApplicationLocator(), code);
            if (code.Contains("IClinicApplicationService", StringComparison.Ordinal))
                apiClinicAppUsers.Add(relative);
            if (code.Contains("ClinicApplication", StringComparison.Ordinal))
                apiClinicAppImplUsers.Add(relative);
        }
        Assert.Equal([applicationServices], apiClinicAppUsers.Order(StringComparer.Ordinal));
        Assert.Equal([applicationServices], apiClinicAppImplUsers.Order(StringComparer.Ordinal));

        // ISP & DIP guard: API controllers must depend on segregated interfaces and avoid service locator.
        var controllersDir = Path.Combine(root, "backend", "src", "Hosts", "GabineteFlow.Api", "Controllers");
        foreach (var path in Directory.EnumerateFiles(controllersDir, "*.cs", SearchOption.AllDirectories))
        {
            var code = File.ReadAllText(path);
            Assert.DoesNotContain("IClinicApplicationService", code, StringComparison.Ordinal);
            Assert.DoesNotContain("IClinicRepository", code, StringComparison.Ordinal);
            Assert.DoesNotContain("IDocumentSigningService", code, StringComparison.Ordinal);
            Assert.DoesNotContain("ITeamAdministrationService", code, StringComparison.Ordinal);
            Assert.DoesNotContain("RequestServices.GetService", code, StringComparison.Ordinal);
            Assert.DoesNotContain("RequestServices.GetRequiredService", code, StringComparison.Ordinal);
        }

        var signingLockPath = Path.Combine(
            root,
            "backend",
            "src",
            "Hosts",
            "GabineteFlow.Api",
            "Signing",
            "SigningModeLockMiddleware.cs"
        );
        var signingLockCode = File.ReadAllText(signingLockPath);
        Assert.DoesNotContain(
            "RequestServices.GetRequiredService",
            signingLockCode,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("IDocumentSigningService", signingLockCode, StringComparison.Ordinal);
    }

    private static IEnumerable<Type> ServiceAndElementTypes(Type type)
    {
        yield return type;
        var elementType = type.IsArray
            ? type.GetElementType()
            : type.GetInterfaces()
                .Prepend(type)
                .Where(candidate =>
                    candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(IEnumerable<>)
                )
                .Select(candidate => candidate.GetGenericArguments()[0])
                .FirstOrDefault();
        if (elementType is not null)
            yield return elementType;
    }

    private static void AssertNoForbiddenFrameworkReferences(string[] references) =>
        Assert.DoesNotContain(
            references,
            name =>
                name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
                || name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal)
                || name.StartsWith("Npgsql", StringComparison.Ordinal)
                || name == "Resend"
        );

    [GeneratedRegex(
        @"\bGet(?:Required)?Service\s*<\s*(?:[\w.]+\.)?IClinicApplicationService\s*>|\btypeof\s*\(\s*(?:[\w.]+\.)?IClinicApplicationService\s*\)"
    )]
    private static partial Regex ClinicApplicationServiceLocator();

    [GeneratedRegex(
        @"\bGet(?:Required)?Service\s*<\s*(?:[\w.]+\.)?ClinicApplication\s*>|\btypeof\s*\(\s*(?:[\w.]+\.)?ClinicApplication\s*\)"
    )]
    private static partial Regex ClinicApplicationLocator();

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "GabineteFlow.slnx")))
                return dir.FullName;
        throw new InvalidOperationException("Raiz do repositório não encontrada.");
    }
}
