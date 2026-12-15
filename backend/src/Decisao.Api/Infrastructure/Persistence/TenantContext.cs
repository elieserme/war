namespace Decisao.Api.Infrastructure.Persistence;

/// <summary>
/// Who the request acts for: the company (tenant_id) and the user. Set once the caller is
/// authenticated (or by a job, or by the signup of a new company); the global query filter
/// and the interceptors of the context read it. Without a company, a query on a company
/// table finds nothing.
/// </summary>
public sealed class TenantContext
{
    public string TenantId { get; private set; } = "";
    public Guid? ActorId { get; private set; }

    public bool HasTenant => TenantId.Length > 0;

    /// <summary>The entities of the synced tables the write of the request changed (Infrastructure/Sync)</summary>
    public HashSet<string> Touched { get; } = [];

    public void Set(string tenantId, Guid? actorId)
    {
        TenantId = tenantId;
        ActorId = actorId;
    }
}
