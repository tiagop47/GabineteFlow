using Npgsql;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class TestPostgresConfigurationTests
{
    [Fact]
    public void Explicit_test_server_always_takes_precedence()
    {
        const string connection = "Host=explicit-test-server;Database=postgres;Username=tests";
        Assert.Equal(connection, TestPostgres.Resolve(connection, null));
    }

    [Fact]
    public void Local_password_is_escaped_and_only_the_local_maintenance_database_is_selected()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "gabineteflow-config-test-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, ".env");
        try
        {
            File.WriteAllText(
                path,
                "ConnectionStrings__Admin=must-not-be-used\nPOSTGRES_PASSWORD='A;b\" c=d'\n"
            );
            var connection = new NpgsqlConnectionStringBuilder(TestPostgres.Resolve(null, directory));
            Assert.Equal("A;b\" c=d", connection.Password);
            Assert.Equal("127.0.0.1", connection.Host);
            Assert.Equal(55432, connection.Port);
            Assert.Equal("postgres", connection.Database);
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(directory);
        }
    }

    [Fact]
    public void Missing_configuration_does_not_invent_credentials()
    {
        Assert.Null(TestPostgres.Resolve(null, null));
    }

    [Fact]
    public void Repository_root_is_discovered_from_a_nested_working_directory()
    {
        var root = Path.Combine(Path.GetTempPath(), "gabineteflow-root-" + Guid.NewGuid().ToString("N"));
        var nested = Path.Combine(root, "backend", "Tests", "bin");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(root, "compose.yaml"), "services: {}\n");
        File.WriteAllText(Path.Combine(root, "GabineteFlow.slnx"), "<Solution />\n");
        try
        {
            Assert.Equal(root, TestPostgres.FindRepositoryRoot(nested));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Repository_root_skips_candidates_with_only_compose_yaml()
    {
        var root = Path.Combine(Path.GetTempPath(), "gabineteflow-root-" + Guid.NewGuid().ToString("N"));
        var middle = Path.Combine(root, "middle");
        var inner = Path.Combine(middle, "inner");
        Directory.CreateDirectory(Path.Combine(inner, "backend"));
        // Only the outermost directory pairs compose.yaml with the root solution file; the
        // middle candidate has compose.yaml alone and the inner one keeps its solution file
        // one level too deep, so the upward search must skip both.
        File.WriteAllText(Path.Combine(root, "compose.yaml"), "services: {}\n");
        File.WriteAllText(Path.Combine(root, "GabineteFlow.slnx"), "<Solution />\n");
        File.WriteAllText(Path.Combine(middle, "compose.yaml"), "services: {}\n");
        File.WriteAllText(Path.Combine(inner, "compose.yaml"), "services: {}\n");
        File.WriteAllText(Path.Combine(inner, "backend", "GabineteFlow.slnx"), "<Solution />\n");
        try
        {
            Assert.Equal(root, TestPostgres.FindRepositoryRoot(inner));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
