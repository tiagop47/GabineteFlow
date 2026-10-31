using System.Diagnostics;
using System.Globalization;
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
    public string? SslMode { get; init; }

    public string BuildConnectionString()
    {
        if (!string.IsNullOrWhiteSpace(ConnectionString))
        {
            var configured = new MySqlConnectionStringBuilder(ConnectionString.Trim());
            return configured.ConnectionString;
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
            SslMode = ResolveSslMode(SslMode),
        };
        return builder.ConnectionString;
    }

    private static MySqlSslMode ResolveSslMode(string? sslMode)
    {
        if (!string.IsNullOrWhiteSpace(sslMode) && Enum.TryParse<MySqlSslMode>(sslMode, true, out var parsed))
        {
            return parsed;
        }

        // Por omissão usa Preferred: tenta TLS se o servidor MariaDB suportar; se correr
        // localmente na clínica ou sem certificados CA, autentica com user e password normal.
        return MySqlSslMode.Preferred;
    }
}

/// <summary>
/// Adaptador de integração com MariaDB/XD.
/// Todas as consultas operam estritamente em transações READ ONLY com colunas nomeadas e mapeamento tipado.
/// </summary>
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

    private bool Configured =>
        !string.IsNullOrWhiteSpace(settings.ConnectionString)
        || (!string.IsNullOrWhiteSpace(settings.Host) && !string.IsNullOrWhiteSpace(settings.User));

    private static Guid DeterministicGuid(string input)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes(input));
        return new Guid(hash);
    }

    private const string CustomerColumns =
        "Id, KeyId, COALESCE(NULLIF(Name, ''), BusinessName, KeyId) AS CustomerName, Vat, Email1, COALESCE(NULLIF(MobilePhone1, ''), Phone1) AS Phone, Inactive";

    public Task<IReadOnlyList<XdCustomer>> SearchCustomersAsync(
        string query,
        int afterId,
        CancellationToken ct
    ) =>
        QueryReadOnlyAsync(
                $"SELECT {CustomerColumns} FROM entities WHERE EntityType = @type AND Id > @after AND Inactive = 0 AND (LOCATE(@query, Name) > 0 OR LOCATE(@query, Vat) > 0) ORDER BY Id LIMIT 30",
                cmd =>
                {
                    cmd.Parameters.AddWithValue("@query", query);
                    cmd.Parameters.AddWithValue("@after", afterId);
                },
                MapCustomer,
                "SearchCustomers",
                ct
            )
            .ContinueWith(t => (IReadOnlyList<XdCustomer>)t.Result, ct);

    public Task<IReadOnlyList<XdCustomer>> GetAllCustomersAsync(CancellationToken ct) =>
        QueryReadOnlyAsync(
                $"SELECT {CustomerColumns} FROM entities WHERE EntityType = @type AND Inactive = 0 ORDER BY Id",
                null,
                MapCustomer,
                "GetAllCustomers",
                ct
            )
            .ContinueWith(t => (IReadOnlyList<XdCustomer>)t.Result, ct);

    public async Task<XdCustomer?> GetCustomerAsync(int id, CancellationToken ct)
    {
        var list = await QueryReadOnlyAsync(
            $"SELECT {CustomerColumns} FROM entities WHERE EntityType = @type AND Id = @id LIMIT 1",
            cmd => cmd.Parameters.AddWithValue("@id", id),
            MapCustomer,
            "GetCustomer",
            ct
        );
        return list.SingleOrDefault();
    }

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
            var nextKey = Convert.ToInt64(nextKeyObj).ToString();

            var entityGuid = Guid.NewGuid().ToString();
            var syncGuid = Guid.NewGuid().ToString();

            const string insertSql =
                @"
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
            insertCmd.Parameters.AddWithValue(
                "@vat",
                string.IsNullOrWhiteSpace(taxNumber) ? null : taxNumber.Trim()
            );
            insertCmd.Parameters.AddWithValue(
                "@email",
                string.IsNullOrWhiteSpace(email) ? null : email.Trim()
            );
            insertCmd.Parameters.AddWithValue(
                "@phone",
                string.IsNullOrWhiteSpace(phone) ? null : phone.Trim()
            );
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

            return new XdCustomer(
                id,
                nextKey,
                name.Trim(),
                taxNumber?.Trim(),
                email?.Trim(),
                phone?.Trim(),
                false
            );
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

    public async Task<IReadOnlyList<XdMethodTotal>> GetDailyTotalsAsync(DateOnly date, CancellationToken ct)
    {
        const string sql =
            @"
            SELECT
                COALESCE(p.Description, 'Outro') AS MethodName,
                COALESCE(SUM(d.Total), 0) AS Total
            FROM documentsheaders d
            LEFT JOIN xconfigpaymenttypes p ON d.PaymentType = p.Id
            WHERE d.CreationDate >= @date AND d.CreationDate < @until AND d.Deleted = 0
            GROUP BY p.Description";

        var list = await QueryReadOnlyAsync(
            sql,
            cmd =>
            {
                cmd.Parameters.AddWithValue("@date", date.ToDateTime(TimeOnly.MinValue));
                cmd.Parameters.AddWithValue("@until", date.AddDays(1).ToDateTime(TimeOnly.MinValue));
            },
            MapMethodTotal,
            "DailyTotals",
            ct
        );
        return list;
    }

    public async Task<IReadOnlyList<XdEmployee>> GetEmployeesAsync(CancellationToken ct)
    {
        const string sql =
            @"
            SELECT
                Id,
                COALESCE(NULLIF(SalesKeyId, ''), CAST(Id AS CHAR)) AS SalesKeyId,
                Name,
                Inactive
            FROM users
            WHERE Inactive = 0
            ORDER BY Id";

        var list = await QueryReadOnlyAsync(sql, null, MapEmployee, "GetEmployees", ct);
        return list;
    }

    public async Task<IReadOnlyList<XdEmployeeDailyTotal>> GetDailyTotalsByEmployeeAsync(
        DateOnly date,
        CancellationToken ct
    )
    {
        const string sql =
            @"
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

        var rows = await QueryReadOnlyAsync(
            sql,
            cmd =>
            {
                cmd.Parameters.AddWithValue("@date", date.ToDateTime(TimeOnly.MinValue));
                cmd.Parameters.AddWithValue("@until", date.AddDays(1).ToDateTime(TimeOnly.MinValue));
            },
            reader =>
                (
                    EmployeeId: reader.GetInt32(reader.GetOrdinal("EmployeeId")),
                    EmployeeName: reader.GetString(reader.GetOrdinal("EmployeeName")),
                    MethodName: reader.GetString(reader.GetOrdinal("MethodName")),
                    Total: reader.GetDecimal(reader.GetOrdinal("Total"))
                ),
            "DailyTotalsByEmployee",
            ct
        );

        var map = new Dictionary<int, (string Name, List<XdEmployeeMethodTotal> Methods)>();
        foreach (var row in rows)
        {
            if (!map.TryGetValue(row.EmployeeId, out var entry))
            {
                entry = (row.EmployeeName, new List<XdEmployeeMethodTotal>());
                map[row.EmployeeId] = entry;
            }
            entry.Methods.Add(new XdEmployeeMethodTotal(row.MethodName, row.Total));
        }

        return map.Select(kv => new XdEmployeeDailyTotal(
                kv.Key,
                kv.Value.Name,
                kv.Value.Methods.Sum(m => m.Total),
                kv.Value.Methods
            ))
            .ToList();
    }

    // Sales invoices only (not credit notes, receipts, quotes or stock moves); CreationDate is XD local time.
    private const string BilledDaysSql =
        @"
            SELECT d.EntityKeyId AS CustomerKey, DATE(d.CreationDate) AS BilledOn
            FROM documentsheaders d
            JOIN xconfigdocumentstypes t ON t.Id = d.DocumentTypeId
            WHERE d.Deleted = 0
              AND t.InvoiceType IN ('FT', 'FR', 'FS')
              AND d.CreationDate >= @from AND d.CreationDate < @until
              AND d.EntityKeyId IN ({0})
            GROUP BY d.EntityKeyId, DATE(d.CreationDate)";

    public async Task<IReadOnlyList<XdBilledDay>> GetBilledDaysAsync(
        IReadOnlyCollection<string> customerKeys,
        DateOnly from,
        DateOnly to,
        CancellationToken ct
    )
    {
        var result = new List<XdBilledDay>();
        // Bounded IN lists, one parameter per key: never interpolate customer keys into SQL.
        foreach (var chunk in customerKeys.Distinct(StringComparer.OrdinalIgnoreCase).Chunk(200))
        {
            var names = chunk.Select((_, index) => $"@k{index}").ToArray();
            result.AddRange(
                await QueryReadOnlyAsync(
                    string.Format(CultureInfo.InvariantCulture, BilledDaysSql, string.Join(", ", names)),
                    cmd =>
                    {
                        cmd.Parameters.AddWithValue("@from", from.ToDateTime(TimeOnly.MinValue));
                        cmd.Parameters.AddWithValue("@until", to.AddDays(1).ToDateTime(TimeOnly.MinValue));
                        for (var index = 0; index < chunk.Length; index++)
                            cmd.Parameters.AddWithValue(names[index], chunk[index]);
                    },
                    reader => new XdBilledDay(
                        reader.GetString(reader.GetOrdinal("CustomerKey")),
                        DateOnly.FromDateTime(reader.GetDateTime(reader.GetOrdinal("BilledOn")))
                    ),
                    "BilledDays",
                    ct
                )
            );
        }
        return result;
    }

    private async Task<List<T>> QueryReadOnlyAsync<T>(
        string sql,
        Action<MySqlCommand>? configureParams,
        Func<MySqlDataReader, T> mapRow,
        string operationName,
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
            configureParams?.Invoke(command);

            var list = new List<T>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                list.Add(mapRow(reader));
            }

            await reader.DisposeAsync();
            await transaction.CommitAsync(ct);

            logger.LogInformation(
                "XD {Operation} succeeded count={Count} connection={ConnectionId} durationMs={DurationMs}",
                operationName,
                list.Count,
                ConnectionId,
                timer.ElapsedMilliseconds
            );

            return list;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(
                "XD {Operation} failed connection={ConnectionId} errorType={ErrorType} durationMs={DurationMs}",
                operationName,
                ConnectionId,
                ex.GetType().Name,
                timer.ElapsedMilliseconds
            );
            throw new XdUnavailableException();
        }
    }

    private static XdCustomer MapCustomer(MySqlDataReader reader)
    {
        var id = reader.GetInt32(reader.GetOrdinal("Id"));
        var keyId = reader.GetString(reader.GetOrdinal("KeyId"));
        var name = reader.GetString(reader.GetOrdinal("CustomerName"));

        var vatOrdinal = reader.GetOrdinal("Vat");
        var vat = reader.IsDBNull(vatOrdinal) ? null : reader.GetString(vatOrdinal);

        var emailOrdinal = reader.GetOrdinal("Email1");
        var email = reader.IsDBNull(emailOrdinal) ? null : reader.GetString(emailOrdinal);

        var phoneOrdinal = reader.GetOrdinal("Phone");
        var phone = reader.IsDBNull(phoneOrdinal) ? null : reader.GetString(phoneOrdinal);

        var inactive = reader.GetBoolean(reader.GetOrdinal("Inactive"));

        return new XdCustomer(id, keyId, name, vat, email, phone, inactive);
    }

    private static XdMethodTotal MapMethodTotal(MySqlDataReader reader)
    {
        var methodOrdinal = reader.GetOrdinal("MethodName");
        var method = reader.IsDBNull(methodOrdinal) ? "Outro" : reader.GetString(methodOrdinal);

        var totalOrdinal = reader.GetOrdinal("Total");
        var total = reader.IsDBNull(totalOrdinal) ? 0m : reader.GetDecimal(totalOrdinal);

        return new XdMethodTotal(method, total);
    }

    private static XdEmployee MapEmployee(MySqlDataReader reader)
    {
        var id = reader.GetInt32(reader.GetOrdinal("Id"));
        var salesKeyId = reader.GetString(reader.GetOrdinal("SalesKeyId"));
        var name = reader.GetString(reader.GetOrdinal("Name"));
        var inactive = reader.GetBoolean(reader.GetOrdinal("Inactive"));

        return new XdEmployee(id, salesKeyId, name, inactive);
    }
}
