using Npgsql;

namespace GabineteFlow.Tests;

// Test-only configuration. Never loads application/production connection strings.
internal static class TestPostgres
{
    internal static string? ConnectionString { get; } =
        Resolve(Environment.GetEnvironmentVariable("GABINETEFLOW_TEST_POSTGRES"), FindRepositoryRoot());

    internal static string? Resolve(string? explicitConnection, string? repositoryRoot)
    {
        if (!string.IsNullOrWhiteSpace(explicitConnection))
        {
            return explicitConnection;
        }

        if (repositoryRoot is null)
        {
            return null;
        }

        var path = Path.Combine(repositoryRoot, ".env");
        if (!File.Exists(path))
        {
            return null;
        }

        var entry = File.ReadLines(path)
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("POSTGRES_PASSWORD=", StringComparison.Ordinal));
        if (entry is null)
        {
            return null;
        }

        var password = entry["POSTGRES_PASSWORD=".Length..].Trim();
        if (password.Length >= 2 && password[0] == password[^1] && password[0] is '\'' or '"')
        {
            password = password[1..^1];
        }

        if (string.IsNullOrWhiteSpace(password))
        {
            return null;
        }

        return new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1",
            Port = 55432,
            Database = "postgres",
            Username = "gabineteflow",
            Password = password,
            Timeout = 5,
        }.ConnectionString;
    }

    private static string? FindRepositoryRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var found = FindRepositoryRoot(start);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    internal static string? FindRepositoryRoot(string start)
    {
        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        {
            if (
                File.Exists(Path.Combine(directory.FullName, "compose.yaml"))
                && File.Exists(Path.Combine(directory.FullName, "GabineteFlow.slnx"))
            )
            {
                return directory.FullName;
            }
        }

        return null;
    }
}
