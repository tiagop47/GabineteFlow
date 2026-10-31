using GabineteFlow.Infrastructure;
using MySqlConnector;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class XdTransportSecurityTests
{
    [Fact]
    public void Xd_defaults_to_preferred_ssl_allowing_standard_credentials_locally()
    {
        var options = new XdOptions
        {
            Host = "127.0.0.1",
            User = "root",
            Password = "secret",
        };
        var builder = new MySqlConnectionStringBuilder(options.BuildConnectionString());
        Assert.Equal(MySqlSslMode.Preferred, builder.SslMode);
        Assert.Equal("127.0.0.1", builder.Server);
        Assert.Equal("secret", builder.Password);
    }

    [Theory]
    [InlineData("Server=xd.internal;User ID=reader;Password=secret;SslMode=None", MySqlSslMode.None)]
    [InlineData(
        "Server=xd.internal;User ID=reader;Password=secret;SslMode=Preferred",
        MySqlSslMode.Preferred
    )]
    [InlineData("Server=xd.internal;User ID=reader;Password=secret;SslMode=Required", MySqlSslMode.Required)]
    [InlineData(
        "Server=xd.internal;User ID=reader;Password=secret;SslMode=VerifyFull",
        MySqlSslMode.VerifyFull
    )]
    public void Xd_connection_string_preserves_explicit_ssl_mode(string connection, MySqlSslMode expectedMode)
    {
        var options = new XdOptions { ConnectionString = connection };
        var builder = new MySqlConnectionStringBuilder(options.BuildConnectionString());
        Assert.Equal(expectedMode, builder.SslMode);
        Assert.Equal("xd.internal", builder.Server);
        Assert.Equal("secret", builder.Password);
    }

    [Fact]
    public void Xd_configured_ssl_mode_is_applied()
    {
        var options = new XdOptions
        {
            Host = "xd.internal",
            User = "reader",
            Password = "secret",
            SslMode = "VerifyFull",
        };
        var builder = new MySqlConnectionStringBuilder(options.BuildConnectionString());
        Assert.Equal(MySqlSslMode.VerifyFull, builder.SslMode);
    }
}
