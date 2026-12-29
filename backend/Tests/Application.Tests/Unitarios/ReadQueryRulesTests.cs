using System.Text.RegularExpressions;

namespace GabineteFlow.Application.Tests.Unitarios;

// docs/API-TIPOS-E-CONSULTAS.md: reads project with Select through navigations, never Include.
public sealed partial class ReadQueryRulesTests
{
    [GeneratedRegex(@"\.(Then)?Include\(")]
    private static partial Regex Include();

    private static DirectoryInfo Sources()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GabineteFlow.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return new DirectoryInfo(Path.Combine(directory.FullName, "backend", "src"));
    }

    [Fact]
    public void No_source_file_uses_include()
    {
        var offenders = Sources()
            .EnumerateFiles("*.cs", SearchOption.AllDirectories)
            .Where(file =>
                !file.FullName.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                && !file.FullName.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && !file.FullName.Contains(
                    $"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}"
                )
            )
            .Where(file => Include().IsMatch(File.ReadAllText(file.FullName)))
            .Select(file => file.Name)
            .ToList();

        Assert.Empty(offenders);
    }
}
