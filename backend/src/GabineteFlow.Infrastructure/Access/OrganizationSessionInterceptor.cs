using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace GabineteFlow.Infrastructure.Access;

/// <summary>Publishes the context's tenant to PostgreSQL (app.organization_id / app.tenant_bypass)
/// so row-level security policies apply the same scope as the EF query filters.
/// Re-applied before a command whenever the scope changed on an already open connection.</summary>
public sealed class OrganizationSessionInterceptor
    : DbConnectionInterceptor,
        IDbCommandInterceptor,
        IDbTransactionInterceptor
{
    public static OrganizationSessionInterceptor Instance { get; } = new();

    private OrganizationSessionInterceptor() { }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        if (eventData.Context is ApplicationDbContext db)
            Apply(connection, db, null);
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default
    )
    {
        if (eventData.Context is ApplicationDbContext db)
            await ApplyAsync(connection, db, null, cancellationToken);
    }

    public override InterceptionResult ConnectionClosing(
        DbConnection connection,
        ConnectionEventData eventData,
        InterceptionResult result
    )
    {
        if (eventData.Context is ApplicationDbContext db)
            db.AppliedOrganizationSession = null;
        return result;
    }

    public override ValueTask<InterceptionResult> ConnectionClosingAsync(
        DbConnection connection,
        ConnectionEventData eventData,
        InterceptionResult result
    )
    {
        if (eventData.Context is ApplicationDbContext db)
            db.AppliedOrganizationSession = null;
        return ValueTask.FromResult(result);
    }

    public InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result
    )
    {
        Refresh(command, eventData);
        return result;
    }

    public async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default
    )
    {
        await RefreshAsync(command, eventData, cancellationToken);
        return result;
    }

    public InterceptionResult<object> ScalarExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<object> result
    )
    {
        Refresh(command, eventData);
        return result;
    }

    public async ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<object> result,
        CancellationToken cancellationToken = default
    )
    {
        await RefreshAsync(command, eventData, cancellationToken);
        return result;
    }

    public InterceptionResult<int> NonQueryExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result
    )
    {
        Refresh(command, eventData);
        return result;
    }

    public async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default
    )
    {
        await RefreshAsync(command, eventData, cancellationToken);
        return result;
    }

    // A rollback also reverts set_config issued inside the transaction: force re-application.
    public void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) =>
        Forget(eventData);

    public Task TransactionRolledBackAsync(
        DbTransaction transaction,
        TransactionEndEventData eventData,
        CancellationToken cancellationToken = default
    )
    {
        Forget(eventData);
        return Task.CompletedTask;
    }

    public void RolledBackToSavepoint(DbTransaction transaction, TransactionEventData eventData) =>
        Forget(eventData);

    public Task RolledBackToSavepointAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        CancellationToken cancellationToken = default
    )
    {
        Forget(eventData);
        return Task.CompletedTask;
    }

    private static void Forget(DbContextEventData eventData)
    {
        if (eventData.Context is ApplicationDbContext db)
            db.AppliedOrganizationSession = null;
    }

    private static void Refresh(DbCommand command, CommandEventData eventData)
    {
        if (
            eventData.Context is ApplicationDbContext db
            && command.Connection is { } connection
            && db.AppliedOrganizationSession != Session(db)
        )
            Apply(connection, db, command.Transaction);
    }

    private static async Task RefreshAsync(
        DbCommand command,
        CommandEventData eventData,
        CancellationToken ct
    )
    {
        if (
            eventData.Context is ApplicationDbContext db
            && command.Connection is { } connection
            && db.AppliedOrganizationSession != Session(db)
        )
            await ApplyAsync(connection, db, command.Transaction, ct);
    }

    private static string Session(ApplicationDbContext db) =>
        db.ScopedOrganizationId is { } organization ? organization.ToString() : "system";

    private static void Apply(DbConnection connection, ApplicationDbContext db, DbTransaction? transaction)
    {
        var session = Session(db);
        using var command = Create(connection, transaction, session);
        command.ExecuteNonQuery();
        db.AppliedOrganizationSession = session;
    }

    private static async Task ApplyAsync(
        DbConnection connection,
        ApplicationDbContext db,
        DbTransaction? transaction,
        CancellationToken ct
    )
    {
        var session = Session(db);
        await using var command = Create(connection, transaction, session);
        await command.ExecuteNonQueryAsync(ct);
        db.AppliedOrganizationSession = session;
    }

    private static DbCommand Create(DbConnection connection, DbTransaction? transaction, string session)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        // Session-level (is_local=false) so the value survives transactions on this connection;
        // pooled connections are reset on return, and every open re-applies the current scope.
        command.CommandText =
            "SELECT set_config('app.organization_id', @organization, false), set_config('app.tenant_bypass', @bypass, false)";
        var organization = command.CreateParameter();
        organization.ParameterName = "organization";
        organization.Value = session == "system" ? "" : session;
        var bypass = command.CreateParameter();
        bypass.ParameterName = "bypass";
        bypass.Value = session == "system" ? "on" : "off";
        command.Parameters.Add(organization);
        command.Parameters.Add(bypass);
        return command;
    }
}
