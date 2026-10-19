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
}
