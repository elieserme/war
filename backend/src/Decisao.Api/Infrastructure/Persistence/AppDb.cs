namespace Decisao.Api.Infrastructure.Persistence;

/// <summary>
/// The database of a scope (a request, a job): its SQL (connection and transaction), the
/// company and user it acts for, and its audit trail. Global tables (companies, users, tokens)
/// and company tables share one schema with tenant_id leading the keys of the latter (tenant by
/// discriminator); the reads and writes of <see cref="Sql"/> put the company of the scope.
/// </summary>
public sealed class AppDb(TenantContext tenant, AuditTrail audit, Sql sql)
{
    /// <summary>The audit of the scope, written by the commit of the write (Write.Commit)</summary>
    public AuditTrail Audit => audit;

    /// <summary>The company of the scope</summary>
    public string CurrentTenantId => tenant.TenantId;

    public TenantContext Tenant => tenant;

    /// <summary>The SQL of the scope: its connection and transaction</summary>
    public Sql Sql => sql;
}
