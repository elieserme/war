namespace Decisao.Api.Core;

/// <summary>
/// The SQL of the row level security policies the TenantSecurity migration created and
/// RemoveRowLevelSecurity dropped; kept for those migrations only
/// </summary>
public static class Rls
{
    public const string Setting = "app.tenant_id";

    public static string Enable(string table, bool nullableTenant = false)
    {
        var check = nullableTenant
            ? $"tenant_id is null or tenant_id = current_setting('{Setting}', true)"
            : $"tenant_id = current_setting('{Setting}', true)";
        return $"""
            alter table {table} enable row level security;
            alter table {table} force row level security;
            create policy {table}_tenant on {table} using ({check}) with check ({check});
            """;
    }

    public static string Disable(string table) => $"""
        drop policy if exists {table}_tenant on {table};
        alter table {table} no force row level security;
        alter table {table} disable row level security;
        """;
}
