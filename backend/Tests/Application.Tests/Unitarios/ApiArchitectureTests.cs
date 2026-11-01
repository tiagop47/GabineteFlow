using GabineteFlow.Application.Abstractions;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class ApiArchitectureTests
{
    [Fact]
    public void Controllers_do_not_inject_repositories_database_contexts_or_infrastructure_implementations()
    {
        var controllers = typeof(Program)
            .Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(ControllerBase).IsAssignableFrom(t));
        foreach (var controller in controllers)
        foreach (var parameter in controller.GetConstructors().SelectMany(x => x.GetParameters()))
        {
            var type = parameter.ParameterType;
            Assert.False(
                type.Name.Contains("Repository", StringComparison.Ordinal),
                $"{controller.Name}: {type.Name}"
            );
            Assert.False(
                type.Namespace?.StartsWith("GabineteFlow.Infrastructure", StringComparison.Ordinal) == true,
                $"{controller.Name}: {type.Name}"
            );
            Assert.False(
                type.Name.EndsWith("DbContext", StringComparison.Ordinal),
                $"{controller.Name}: {type.Name}"
            );
        }
    }

    [Fact]
    public void Database_dependencies_are_confined_to_the_api_composition_root()
    {
        var root = FindRoot();
        var api = Path.Combine(root, "backend", "src", "GabineteFlow.Api");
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
            if (composition.Contains(Path.GetRelativePath(api, path)))
                continue;
            var code = File.ReadAllText(path);
            foreach (
                var dependency in new[]
                {
                    "GabineteFlow.Infrastructure",
                    "Microsoft.EntityFrameworkCore",
                    "GabineteFlow.Admin.Core.Persistence",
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

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "GabineteFlow.slnx")))
                return dir.FullName;
        throw new InvalidOperationException("Raiz do repositório não encontrada.");
    }
}
