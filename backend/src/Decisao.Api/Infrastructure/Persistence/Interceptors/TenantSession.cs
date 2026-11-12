using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Decisao.Api.Infrastructure.Persistence.Interceptors;

/// <summary>
/// The company of the connection, for the row level security of the company tables: their
/// policies only show and accept the rows whose tenant_id is the setting app.tenant_id of
/// the session, so a statement that misses its filter (raw SQL, a bug) still sees nothing of
/// another company. Before the first statement with a tenant on a connection, or after the
/// tenant of the context changes, a SET of its own; the statements of EF go as EF wrote
/// them (the same text, so the same prepared statement).
/// </summary>
/// <remarks>
/// A connection just opened has no tenant: a new one never had it, and Npgsql resets the
/// session of one of the pool (RESET ALL / DISCARD ALL) before its first statement, so with
/// no tenant nothing is sent. The request opens the connection once it knows its company
/// (<see cref="Common.Security.Authenticator"/>), so it is one SET a request. A SET inside a
/// transaction that rolls back (or a statement that fails) is undone, so then the setting is
/// taken as unknown and sent again. Added after the TenantSqlGuard.
/// </remarks>
public sealed class TenantSession : DbCommandInterceptor, IDbConnectionInterceptor, IDbTransactionInterceptor
{
    /// <summary>The SET of the tenant, when the session has another one (null when it is the same)</summary>
    private static string? Pending(AppDbContext db)
    {
        var tenant = db.Tenant.TenantId;
        if (db.SessionTenant == tenant)
        {
            return null;
        }
        // Only letters and digits (Documents.IsTenantId), so the value is a literal of its own
        foreach (var c in tenant)
        {
            if (!char.IsAsciiLetterOrDigit(c))
            {
                throw new InvalidOperationException("tenant id with a character other than a letter or a digit");
            }
        }
        db.SessionTenant = tenant;
        return $"set app.tenant_id = '{tenant}'";
    }

    private static void Before(DbCommand command, CommandEventData data)
    {
        if (data.Context is AppDbContext db && Pending(db) is { } set)
        {
            Run(db, command, set);
        }
    }

    private static async ValueTask BeforeAsync(DbCommand command, CommandEventData data, CancellationToken ct)
    {
        if (data.Context is AppDbContext db && Pending(db) is { } set)
        {
            await RunAsync(db, command.Connection!, command.Transaction, set, ct);
        }
    }

    private static void Run(AppDbContext db, DbCommand command, string set)
    {
        try
        {
            using var own = command.Connection!.CreateCommand();
            own.CommandText = set;
            own.Transaction = command.Transaction;
            own.ExecuteNonQuery();
        }
        catch
        {
            db.SessionTenant = null;
            throw;
        }
    }

    private static async Task RunAsync(AppDbContext db, DbConnection connection, DbTransaction? tx, string set, CancellationToken ct)
    {
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = set;
            command.Transaction = tx;
            await command.ExecuteNonQueryAsync(ct);
        }
        catch
        {
            db.SessionTenant = null;
            throw;
        }
    }

    /// <summary>
    /// Sets the tenant of the context on the session of a command EF does not run (the
    /// reports): a statement of its own, when the session has another one
    /// </summary>
    public static async Task Apply(AppDbContext db, DbConnection connection, DbTransaction? tx, CancellationToken ct)
    {
        if (Pending(db) is { } set)
        {
            await RunAsync(db, connection, tx, set, ct);
        }
    }

    private static void Forget(DbContext? context)
    {
        if (context is AppDbContext db)
        {
            db.SessionTenant = null;
        }
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result)
    {
        Before(command, eventData);
        return result;
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        await BeforeAsync(command, eventData, cancellationToken);
        return result;
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData,
        InterceptionResult<int> result)
    {
        Before(command, eventData);
        return result;
    }

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        await BeforeAsync(command, eventData, cancellationToken);
        return result;
    }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData,
        InterceptionResult<object> result)
    {
        Before(command, eventData);
        return result;
    }

    public override async ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        await BeforeAsync(command, eventData, cancellationToken);
        return result;
    }

    public override void CommandFailed(DbCommand command, CommandErrorEventData eventData) => Forget(eventData.Context);

    public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        Forget(eventData.Context);
        return Task.CompletedTask;
    }

    // Npgsql resets the session of a connection of the pool: no tenant
    private static void Opened(DbContext? context)
    {
        if (context is AppDbContext db)
        {
            db.SessionTenant = "";
        }
    }

    void IDbConnectionInterceptor.ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) =>
        Opened(eventData.Context);

    Task IDbConnectionInterceptor.ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData,
        CancellationToken cancellationToken)
    {
        Opened(eventData.Context);
        return Task.CompletedTask;
    }

    void IDbConnectionInterceptor.ConnectionClosed(DbConnection connection, ConnectionEndEventData eventData) =>
        Forget(eventData.Context);

    Task IDbConnectionInterceptor.ConnectionClosedAsync(DbConnection connection, ConnectionEndEventData eventData)
    {
        Forget(eventData.Context);
        return Task.CompletedTask;
    }

    void IDbTransactionInterceptor.TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) =>
        Forget(eventData.Context);

    Task IDbTransactionInterceptor.TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData,
        CancellationToken cancellationToken)
    {
        Forget(eventData.Context);
        return Task.CompletedTask;
    }

    void IDbTransactionInterceptor.RolledBackToSavepoint(DbTransaction transaction, TransactionEventData eventData) =>
        Forget(eventData.Context);

    Task IDbTransactionInterceptor.RolledBackToSavepointAsync(DbTransaction transaction, TransactionEventData eventData,
        CancellationToken cancellationToken)
    {
        Forget(eventData.Context);
        return Task.CompletedTask;
    }

    void IDbTransactionInterceptor.TransactionFailed(DbTransaction transaction, TransactionErrorEventData eventData) =>
        Forget(eventData.Context);

    Task IDbTransactionInterceptor.TransactionFailedAsync(DbTransaction transaction, TransactionErrorEventData eventData,
        CancellationToken cancellationToken)
    {
        Forget(eventData.Context);
        return Task.CompletedTask;
    }
}
