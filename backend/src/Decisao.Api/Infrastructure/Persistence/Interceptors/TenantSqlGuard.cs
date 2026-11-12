using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Decisao.Api.Infrastructure.Persistence.Interceptors;

/// <summary>
/// With TENANT_SQL_CHECK (tests and dev), a statement that reads or writes a company table
/// without naming tenant_id fails: the guard against a query that leaks across companies
/// (raw SQL, a filter ignored by mistake). The statements that must cross companies (jobs,
/// deletion of a company) carry the comment -- all-tenants.
/// </summary>
public sealed partial class TenantSqlGuard : DbCommandInterceptor
{
    private static readonly Regex Tables = BuildTables();

    private static Regex BuildTables() =>
        new(@"(?:from|join|update|into)\s+(?:""?public""?\.)?""?(" + string.Join("|", TenantTables.Names) + @")""?(?![A-Za-z0-9_])",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result)
    {
        Check(command);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Check(command);
        return ValueTask.FromResult(result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Check(command);
        return ValueTask.FromResult(result);
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Check(command);
        return ValueTask.FromResult(result);
    }

    private static void Check(DbCommand command) => Verify(command.CommandText);

    /// <summary>The check, for the statements that do not go through EF (the reports)</summary>
    public static void Verify(string sql)
    {
        if (sql.Contains("-- all-tenants", StringComparison.Ordinal) || sql.Contains("__EFMigrationsHistory", StringComparison.Ordinal))
        {
            return;
        }
        if (Tables.IsMatch(sql) && !sql.Contains("tenant_id", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("statement on a company table without tenant_id: " + sql);
        }
    }
}
