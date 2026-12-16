using System.Text.RegularExpressions;

namespace Decisao.Api.Infrastructure.Persistence;

/// <summary>
/// With TENANT_SQL_CHECK (tests and dev), a statement that reads or writes a company table
/// without naming tenant_id fails: the guard against a query that leaks across companies
/// (raw SQL, a filter ignored by mistake). The statements that must cross companies (jobs,
/// deletion of a company) carry the comment -- all-tenants.
/// </summary>
public static class TenantSqlGuard
{
    private static readonly Regex Tables = BuildTables();

    private static Regex BuildTables() =>
        new(@"(?:from|join|update|into)\s+(?:""?public""?\.)?""?(" + string.Join("|", TenantTables.Names) + @")""?(?![A-Za-z0-9_])",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>The check of a statement (every statement of <see cref="Sql"/>, the reports)</summary>
    public static void Verify(string sql)
    {
        if (sql.Contains("-- all-tenants", StringComparison.Ordinal))
        {
            return;
        }
        if (Tables.IsMatch(sql) && !sql.Contains("tenant_id", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("statement on a company table without tenant_id: " + sql);
        }
    }
}
