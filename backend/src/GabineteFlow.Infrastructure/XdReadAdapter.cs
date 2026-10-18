using System.ComponentModel;
using System.Diagnostics;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Exceptions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MySqlConnector;

namespace GabineteFlow.Infrastructure;

public sealed class XdOptions
{
    public string? ConnectionId { get; init; }
    public string ConnectionString { get; init; } = "";
    public string? Host { get; init; }
    public int Port { get; init; } = 3308;
    public string Database { get; init; } = "xd";
    public string? User { get; init; }
    public string? Password { get; init; }
    public string? CustomerEntityType { get; init; }

    public string BuildConnectionString()
    {
        if (!string.IsNullOrWhiteSpace(ConnectionString))
        {
            return ConnectionString.Trim();
        }

        if (string.IsNullOrWhiteSpace(Host) || string.IsNullOrWhiteSpace(User))
        {
            return "";
        }

        var builder = new MySqlConnectionStringBuilder
        {
            Server = Host.Trim(),
            Port = (uint)(Port > 0 ? Port : 3308),
            Database = string.IsNullOrWhiteSpace(Database) ? "xd" : Database.Trim(),
            UserID = User.Trim(),
            Password = Password ?? "",
            ConnectionTimeout = 3,
            DefaultCommandTimeout = 3,
        };
        return builder.ConnectionString;
    }
}

// Derived from Plugin.Infrastructure EntidadeRepository / Entidade mapping. No schema creation or writes.
public sealed class XdReadAdapter(IOptions<XdOptions> options, ILogger<XdReadAdapter> logger)
    : IXdIntegrationService
{
    private readonly XdOptions settings = options.Value;
    private string EffectiveConnectionString => settings.BuildConnectionString();

    private int EffectiveCustomerEntityType =>
        int.TryParse(settings.CustomerEntityType, out var type) ? type : 0;

    public Guid ConnectionId =>
        Guid.TryParse(settings.ConnectionId, out var id) && id != Guid.Empty
            ? id
            : (Configured ? DeterministicGuid(EffectiveConnectionString) : Guid.Empty);

    public XdCapabilities Capabilities => new(Configured, Configured, false, Configured, false);

    private bool Configured => !string.IsNullOrWhiteSpace(EffectiveConnectionString);

    private static Guid DeterministicGuid(string input)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes(input));
        return new Guid(hash);
    }

    private const string Columns =
        "Id, KeyId, COALESCE(NULLIF(Name, ''), BusinessName, KeyId), Vat, Email1, COALESCE(NULLIF(MobilePhone1, ''), Phone1), Inactive";

    public Task<IReadOnlyList<XdCustomer>> SearchCustomersAsync(
        string query,
        int afterId,
        CancellationToken ct
    ) =>
        ReadAsync(
            $"SELECT {Columns} FROM entities WHERE EntityType = @type AND Id > @after AND Inactive = 0 AND (LOCATE(@query, Name) > 0 OR LOCATE(@query, Vat) > 0) ORDER BY Id LIMIT 30",
            cmd =>
            {
                cmd.Parameters.AddWithValue("@query", query);
                cmd.Parameters.AddWithValue("@after", afterId);
            },
            ct
        );

    public Task<IReadOnlyList<XdCustomer>> GetAllCustomersAsync(CancellationToken ct) =>
        ReadAsync(
            $"SELECT {Columns} FROM entities WHERE EntityType = @type AND Inactive = 0 ORDER BY Id",
            _ => { },
            ct
        );

    public async Task<XdCustomer?> GetCustomerAsync(int id, CancellationToken ct) =>
    (
        await ReadAsync(
            $"SELECT {Columns} FROM entities WHERE EntityType = @type AND Id = @id LIMIT 1",
            cmd => cmd.Parameters.AddWithValue("@id", id),
            ct
        )
    ).SingleOrDefault();

    public async Task<XdCustomer> CreateCustomerAsync(
        string name,
        string? email,
        string? phone,
        string? taxNumber,
        CancellationToken ct
    )
    {
        if (!Configured)
            throw new XdNotConfiguredException();

        var timer = Stopwatch.StartNew();
        try
        {
            var builder = new MySqlConnectionStringBuilder(EffectiveConnectionString)
            {
                ConnectionTimeout = 5,
                DefaultCommandTimeout = 5,
            };

            await using var connection = new MySqlConnection(builder.ConnectionString);
            await connection.OpenAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);

            var nextKeyCmd = new MySqlCommand(
                "SELECT COALESCE(MAX(CAST(KeyId AS UNSIGNED)), 0) + 1 FROM entities",
                connection,
                transaction
            );
            var nextKeyObj = await nextKeyCmd.ExecuteScalarAsync(ct);
            var nextKey = Convert.ToInt64(nextKeyObj)
                .ToString();

            var entityGuid = Guid.NewGuid()
                .ToString();
            var syncGuid = Guid.NewGuid()
                .ToString();

            var insertSql = @"
                INSERT INTO entities (
                    KeyId, EntityType, Name, Vat, Email1, ContactEmail, Phone1, MobilePhone1,
                    Country, IdentificationIssuerCountry, EntityGuid, SyncGuid, Inactive
                ) VALUES (
                    @keyId, @type, @name, @vat, @email, @email, @phone, @phone,
                    'PT', 'PT', @entityGuid, @syncGuid, 0
                );
                SELECT LAST_INSERT_ID();";

            await using var insertCmd = new MySqlCommand(insertSql, connection, transaction);
            insertCmd.Parameters.AddWithValue("@keyId", nextKey);
            insertCmd.Parameters.AddWithValue("@type", EffectiveCustomerEntityType);
            insertCmd.Parameters.AddWithValue("@name", name.Trim());
            insertCmd.Parameters.AddWithValue("@vat", string.IsNullOrWhiteSpace(taxNumber) ? null : taxNumber.Trim());
            insertCmd.Parameters.AddWithValue("@email", string.IsNullOrWhiteSpace(email) ? null : email.Trim());
            insertCmd.Parameters.AddWithValue("@phone", string.IsNullOrWhiteSpace(phone) ? null : phone.Trim());
            insertCmd.Parameters.AddWithValue("@entityGuid", entityGuid);
            insertCmd.Parameters.AddWithValue("@syncGuid", syncGuid);

            var idObj = await insertCmd.ExecuteScalarAsync(ct);
            var id = Convert.ToInt32(idObj);

            await transaction.CommitAsync(ct);

            logger.LogInformation(
                "XD customer created id={CustomerId} key={CustomerKey} durationMs={DurationMs}",
                id,
                nextKey,
                timer.ElapsedMilliseconds
            );

            return new XdCustomer(id, nextKey, name.Trim(), taxNumber?.Trim(), email?.Trim(), phone?.Trim(), false);
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "XD CreateCustomer failed connection={ConnectionId} durationMs={DurationMs}",
                ConnectionId,
                timer.ElapsedMilliseconds
            );
            throw new XdUnavailableException();
        }
    }

    private async Task<IReadOnlyList<XdCustomer>> ReadAsync(
        string sql,
        Action<MySqlCommand> parameters,
        CancellationToken ct
    )
    {
        if (!Configured)
            throw new XdNotConfiguredException();
        var timer = Stopwatch.StartNew();
        try
        {
            var builder = new MySqlConnectionStringBuilder(EffectiveConnectionString)
            {
                ConnectionTimeout = 3,
                DefaultCommandTimeout = 3,
            };
            await using var connection = new MySqlConnection(builder.ConnectionString);
            await connection.OpenAsync(ct);
            // In addition to SELECT-only credentials, the transaction disallows accidental mutations.
            await using (var mode = new MySqlCommand("SET TRANSACTION READ ONLY", connection))
                await mode.ExecuteNonQueryAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);
            await using var command = new MySqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("@type", EffectiveCustomerEntityType);
            parameters(command);
            var result = new List<XdCustomer>();
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                    result.Add(
                        new(
                            reader.GetInt32(0),
                            reader.GetString(1),
                            reader.GetString(2),
                            reader.IsDBNull(3) ? null : reader.GetString(3),
                            reader.IsDBNull(4) ? null : reader.GetString(4),
                            reader.IsDBNull(5) ? null : reader.GetString(5),
                            reader.GetBoolean(6)
                        )
                    );
            }

            await transaction.CommitAsync(ct);
            logger.LogInformation(
                "XD read succeeded connection={ConnectionId} durationMs={DurationMs}",
                ConnectionId,
                timer.ElapsedMilliseconds
            );
            return result;
        }
        catch (Exception ex)
            when (
                ex is MySqlException or TimeoutException or InvalidCastException or ArgumentException
                    or Win32Exception or AuthenticationException
            )
        {
            // Do not log provider messages: they may contain connection or patient details.
            logger.LogWarning(
                "XD read failed connection={ConnectionId} errorType={ErrorType} durationMs={DurationMs}",
                ConnectionId,
                ex.GetType()
                    .Name,
                timer.ElapsedMilliseconds
            );
            throw new XdUnavailableException();
        }
    }

    public async Task<IReadOnlyList<XdMethodTotal>> GetDailyTotalsAsync(DateOnly date, CancellationToken ct)
    {
        if (!Configured)
            throw new XdNotConfiguredException();
        try
        {
            var builder = new MySqlConnectionStringBuilder(EffectiveConnectionString)
            {
                ConnectionTimeout = 3,
                DefaultCommandTimeout = 3,
            };
            await using var connection = new MySqlConnection(builder.ConnectionString);
            await connection.OpenAsync(ct);
            await using (var mode = new MySqlCommand("SET TRANSACTION READ ONLY", connection))
                await mode.ExecuteNonQueryAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);

            var sql = @"
                SELECT
                    COALESCE(p.Description, 'Outro') AS MethodName,
                    COALESCE(SUM(d.Total), 0) AS Total
                FROM documentsheaders d
                LEFT JOIN xconfigpaymenttypes p ON d.PaymentType = p.Id
                WHERE d.CreationDate >= @date AND d.CreationDate < @until AND d.Deleted = 0
                GROUP BY p.Description";

            await using var command = new MySqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("@date", date.ToDateTime(TimeOnly.MinValue));
            command.Parameters.AddWithValue("@until", date.AddDays(1)
                .ToDateTime(TimeOnly.MinValue));

            var list = new List<XdMethodTotal>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var method = reader.IsDBNull(0) ? "Outro" : reader.GetString(0);
                var total = reader.IsDBNull(1) ? 0m : reader.GetDecimal(1);
                list.Add(new XdMethodTotal(method, total));
            }

            await reader.DisposeAsync();
            await transaction.CommitAsync(ct);
            return list;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("XD totals unavailable connection={ConnectionId} errorType={ErrorType}", ConnectionId, ex
                .GetType()
                .Name);
            throw new XdUnavailableException();
        }
    }

    public async Task<IReadOnlyList<XdEmployee>> GetEmployeesAsync(CancellationToken ct)
    {
        if (!Configured)
            throw new XdNotConfiguredException();
        var timer = Stopwatch.StartNew();
        try
        {
            var builder = new MySqlConnectionStringBuilder(EffectiveConnectionString)
            {
                ConnectionTimeout = 3,
                DefaultCommandTimeout = 3,
            };
            await using var connection = new MySqlConnection(builder.ConnectionString);
            await connection.OpenAsync(ct);
            await using (var mode = new MySqlCommand("SET TRANSACTION READ ONLY", connection))
                await mode.ExecuteNonQueryAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);

            var sql =
                "SELECT Id, COALESCE(NULLIF(SalesKeyId, ''), CAST(Id AS CHAR)), Name, Inactive FROM users WHERE Inactive = 0 ORDER BY Id";
            await using var command = new MySqlCommand(sql, connection, transaction);
            var list = new List<XdEmployee>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                list.Add(new XdEmployee(
                    reader.GetInt32(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetBoolean(3)
                ));
            }

            await reader.DisposeAsync();
            await transaction.CommitAsync(ct);
            logger.LogInformation("XD employees read succeeded count={Count} durationMs={DurationMs}", list.Count,
                timer.ElapsedMilliseconds);
            return list;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("XD employees read failed connection={ConnectionId} errorType={ErrorType}", ConnectionId,
                ex.GetType()
                    .Name);
            throw new XdUnavailableException();
        }
    }

    public async Task<IReadOnlyList<XdEmployeeDailyTotal>> GetDailyTotalsByEmployeeAsync(DateOnly date,
        CancellationToken ct)
    {
        if (!Configured)
            throw new XdNotConfiguredException();
        try
        {
            var builder = new MySqlConnectionStringBuilder(EffectiveConnectionString)
            {
                ConnectionTimeout = 3,
                DefaultCommandTimeout = 3,
            };
            await using var connection = new MySqlConnection(builder.ConnectionString);
            await connection.OpenAsync(ct);
            await using (var mode = new MySqlCommand("SET TRANSACTION READ ONLY", connection))
                await mode.ExecuteNonQueryAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);

            var sql = @"
                SELECT
                    COALESCE(d.CreationUserId, 0) AS EmployeeId,
                    COALESCE(u.Name, 'Sem Colaborador') AS EmployeeName,
                    COALESCE(p.Description, 'Outro') AS MethodName,
                    COALESCE(SUM(d.Total), 0) AS Total
                FROM documentsheaders d
                LEFT JOIN users u ON d.CreationUserId = u.Id
                LEFT JOIN xconfigpaymenttypes p ON d.PaymentType = p.Id
                WHERE d.CreationDate >= @date AND d.CreationDate < @until AND d.Deleted = 0
                GROUP BY d.CreationUserId, u.Name, p.Description";

            await using var command = new MySqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("@date", date.ToDateTime(TimeOnly.MinValue));
            command.Parameters.AddWithValue("@until", date.AddDays(1)
                .ToDateTime(TimeOnly.MinValue));

            var map = new Dictionary<int, (string Name, List<XdEmployeeMethodTotal> Methods)>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var empId = reader.GetInt32(0);
                var empName = reader.GetString(1);
                var method = reader.GetString(2);
                var total = reader.GetDecimal(3);

                if (!map.TryGetValue(empId, out var entry))
                {
                    entry = (empName, new List<XdEmployeeMethodTotal>());
                    map[empId] = entry;
                }

                entry.Methods.Add(new XdEmployeeMethodTotal(method, total));
            }

            await reader.DisposeAsync();
            await transaction.CommitAsync(ct);

            return map.Select(kv => new XdEmployeeDailyTotal(
                    kv.Key,
                    kv.Value.Name,
                    kv.Value.Methods.Sum(m => m.Total),
                    kv.Value.Methods
                ))
                .ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("XD employee totals unavailable connection={ConnectionId} errorType={ErrorType}",
                ConnectionId, ex.GetType()
                    .Name);
            throw new XdUnavailableException();
        }
    }
}
