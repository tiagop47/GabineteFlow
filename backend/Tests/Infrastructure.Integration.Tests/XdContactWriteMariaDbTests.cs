using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MySqlConnector;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class DisposableMariaDbFactAttribute : FactAttribute
{
    public DisposableMariaDbFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GABINETEFLOW_TEST_XD_MARIADB")))
        {
            Skip =
                "Configure GABINETEFLOW_TEST_XD_MARIADB com o root de um MariaDB descartável, nunca o XD real.";
        }
    }
}

// The adapter against a real MariaDB with the account the product asks for: SELECT plus UPDATE on three columns.
// The table only reproduces the columns confirmed on the demonstration XD; it is created here and holds fake data.
public sealed class XdContactWriteMariaDbTests : IAsyncLifetime
{
    private const string Key = "K1";
    private readonly Guid connectionId = Guid.NewGuid();

    private readonly string database = "gabineteflow_test_xd_" + Guid.NewGuid().ToString("N");

    private readonly string account = "gf_" + Guid.NewGuid().ToString("N")[..12];

    private readonly string password = Guid.NewGuid().ToString("N");

    private readonly string? root = Environment.GetEnvironmentVariable("GABINETEFLOW_TEST_XD_MARIADB");

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return;
        }

        await RootAsync(
            $"""
            CREATE DATABASE `{database}`;
            CREATE TABLE `{database}`.entities (
              Id int PRIMARY KEY, KeyId varchar(50) NOT NULL, EntityType int NOT NULL DEFAULT 0,
              Name varchar(100), BusinessName varchar(100), Vat varchar(30), Inactive tinyint(1) NOT NULL DEFAULT 0,
              ContactEmail varchar(255), Email1 varchar(255), ContactPhone varchar(20),
              MobilePhone1 varchar(20), MobilePhone2 varchar(20), Phone1 varchar(20), Phone2 varchar(20),
              SyncStamp timestamp NULL DEFAULT NULL
            );
            CREATE USER '{account}'@'%' IDENTIFIED BY '{password}';
            GRANT SELECT ON `{database}`.entities TO '{account}'@'%';
            GRANT UPDATE (MobilePhone1, ContactEmail, SyncStamp) ON `{database}`.entities TO '{account}'@'%';
            """
        );
    }

    public async Task DisposeAsync()
    {
        if (!string.IsNullOrWhiteSpace(root))
        {
            await RootAsync($"DROP DATABASE `{database}`; DROP USER '{account}'@'%';");
        }
    }

    private async Task RootAsync(string sql)
    {
        var builder = new MySqlConnectionStringBuilder(root!) { AllowUserVariables = true };
        await using var connection = new MySqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<Dictionary<string, string?>> RowAsync()
    {
        var builder = new MySqlConnectionStringBuilder(root!) { Database = database };
        await using var connection = new MySqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(
            "SELECT ContactEmail, Email1, ContactPhone, MobilePhone1, MobilePhone2, Phone1, Phone2, Name, Vat, CAST(SyncStamp AS CHAR) AS Stamp FROM entities WHERE Id = 1",
            connection
        );
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        return Enumerable
            .Range(0, reader.FieldCount)
            .ToDictionary(reader.GetName, i => reader.IsDBNull(i) ? null : reader.GetString(i));
    }

    private Task SeedAsync(
        string? mobile1 = null,
        string? mobile2 = null,
        string? phone1 = null,
        string? phone2 = null,
        string? contactEmail = null,
        string? email1 = null,
        string? contactPhone = "210000000"
    )
    {
        static string Sql(string? value)
        {
            return value is null ? "NULL" : $"'{value}'";
        }

        return RootAsync(
            $"""
             INSERT INTO `{database}`.entities
               (Id, KeyId, EntityType, Name, Vat, ContactEmail, Email1, ContactPhone, MobilePhone1, MobilePhone2, Phone1, Phone2)
             VALUES (1, '{Key}', 0, 'Cliente', '123456789', {Sql(contactEmail)}, {Sql(email1)}, {Sql(
                 contactPhone
             )},
               {Sql(mobile1)}, {Sql(mobile2)}, {Sql(phone1)}, {Sql(phone2)});
             """
        );
    }

    private XdReadAdapter Adapter(bool writing = true)
    {
        var server = new MySqlConnectionStringBuilder(root!);
        return new XdReadAdapter(
            Options.Create(
                new XdOptions
                {
                    ConnectionId = connectionId.ToString(),
                    ConnectionString = new MySqlConnectionStringBuilder
                    {
                        Server = server.Server,
                        Port = server.Port,
                        Database = database,
                        UserID = account,
                        Password = password,
                        SslMode = MySqlSslMode.Preferred,
                    }.ConnectionString,
                    CustomerEntityType = "0",
                    ContactWriteEnabled = writing,
                }
            ),
            NullLogger<XdReadAdapter>.Instance
        );
    }

    [DisposableMariaDbFact]
    public async Task Reading_follows_the_decided_order_and_never_uses_contact_phone()
    {
        await SeedAsync(
            null,
            "912000002",
            "212000000",
            contactEmail: "contacto@x.pt",
            email1: "geral@x.pt",
            contactPhone: "913333333"
        );

        var customer = Assert.Single(await Adapter().GetAllCustomersAsync(default));

        Assert.Equal("912000002", customer.Phone);
        Assert.Equal("contacto@x.pt", customer.Email);
        Assert.Equal(customer, await Adapter().GetCustomerAsync(1, default));
    }

    [DisposableMariaDbFact]
    public async Task Only_landlines_or_contact_phone_mean_no_mobile()
    {
        await SeedAsync(phone1: "212000000", contactPhone: "913333333");
        Assert.Null(Assert.Single(await Adapter().GetAllCustomersAsync(default)).Phone);
    }

    [DisposableMariaDbFact]
    public async Task Writing_a_mobile_with_the_limited_account_changes_only_that_field_and_the_stamp()
    {
        await SeedAsync("912000001", phone1: "212000000", contactEmail: "a@x.pt");
        var before = await RowAsync();

        var result = await Adapter()
            .WriteCustomerContactAsync(1, Key, XdContactField.Phone, "912000001", "912000009", default);

        Assert.Equal(XdContactWriteOutcome.Written, result.Outcome);
        var after = await RowAsync();
        Assert.Equal("912000009", after["MobilePhone1"]);
        Assert.False(string.IsNullOrEmpty(after["Stamp"]));
        Assert.Equal(after["Stamp"], result.Stamp);
        foreach (var column in before.Keys.Except(["MobilePhone1", "Stamp"]))
        {
            Assert.Equal(before[column], after[column]);
        }
    }

    [DisposableMariaDbFact]
    public async Task Writing_an_email_goes_to_the_contact_email_and_leaves_the_general_one()
    {
        await SeedAsync(email1: "geral@x.pt");

        var result = await Adapter()
            .WriteCustomerContactAsync(1, Key, XdContactField.Email, "geral@x.pt", "novo@x.pt", default);

        Assert.Equal(XdContactWriteOutcome.Written, result.Outcome);
        var after = await RowAsync();
        Assert.Equal("novo@x.pt", after["ContactEmail"]);
        Assert.Equal("geral@x.pt", after["Email1"]);
    }

    [DisposableMariaDbFact]
    public async Task A_value_changed_in_the_xd_since_it_was_read_is_never_overwritten()
    {
        await SeedAsync("912000005");

        var result = await Adapter()
            .WriteCustomerContactAsync(1, Key, XdContactField.Phone, "912000001", "912000009", default);

        Assert.Equal(XdContactWriteOutcome.Changed, result.Outcome);
        Assert.Equal("912000005", (await RowAsync())["MobilePhone1"]);
    }

    [DisposableMariaDbFact]
    public async Task A_landline_in_the_mobile_field_is_not_overwritten()
    {
        await SeedAsync("212000000", "912000001");

        var result = await Adapter()
            .WriteCustomerContactAsync(1, Key, XdContactField.Phone, "912000001", "912000009", default);

        Assert.Equal(XdContactWriteOutcome.NotWritable, result.Outcome);
        Assert.Equal("212000000", (await RowAsync())["MobilePhone1"]);
    }

    [DisposableMariaDbFact]
    public async Task Two_addresses_in_the_contact_email_are_not_overwritten()
    {
        await SeedAsync(contactEmail: "ana@exemplo.pt; joao@exemplo.pt", email1: "ana@exemplo.pt");
        var before = await RowAsync();

        var result = await Adapter()
            .WriteCustomerContactAsync(
                1,
                Key,
                XdContactField.Email,
                "ana@exemplo.pt",
                "novo@exemplo.pt",
                default
            );

        Assert.Equal(XdContactWriteOutcome.NotWritable, result.Outcome);
        var after = await RowAsync();
        Assert.Equal(before["ContactEmail"], after["ContactEmail"]);
        Assert.Equal(before["Stamp"], after["Stamp"]);
    }

    [DisposableMariaDbFact]
    public async Task Another_key_on_the_same_id_is_not_written()
    {
        await SeedAsync("912000001");

        var result = await Adapter()
            .WriteCustomerContactAsync(1, "OUTRA", XdContactField.Phone, "912000001", "912000009", default);

        Assert.Equal(XdContactWriteOutcome.Changed, result.Outcome);
        Assert.Equal("912000001", (await RowAsync())["MobilePhone1"]);
    }

    [DisposableMariaDbFact]
    public async Task With_writing_off_nothing_is_written()
    {
        await SeedAsync("912000001");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Adapter(false)
                .WriteCustomerContactAsync(1, Key, XdContactField.Phone, "912000001", "912000009", default)
        );

        Assert.Equal("912000001", (await RowAsync())["MobilePhone1"]);
        Assert.False(Adapter(false).Capabilities.CustomerWrite);
    }

    [DisposableMariaDbFact]
    public async Task The_limited_account_cannot_touch_any_other_column()
    {
        await SeedAsync("912000001");
        await using var connection = new MySqlConnection(
            new MySqlConnectionStringBuilder(root!)
            {
                Database = database,
                UserID = account,
                Password = password,
            }.ConnectionString
        );
        await connection.OpenAsync();
        await using var command = new MySqlCommand("UPDATE entities SET Vat = 'X' WHERE Id = 1", connection);

        await Assert.ThrowsAsync<MySqlException>(() => command.ExecuteNonQueryAsync());
    }
}
