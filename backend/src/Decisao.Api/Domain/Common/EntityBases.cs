namespace Decisao.Api.Domain.Common;

/// <summary>
/// A row of a company: tenant_id (the CNPJ of the company) leads its keys. The global query
/// filter of the context keeps every query inside the company of the request, and the tenant
/// writes of Sql stamp it on new rows.
/// </summary>
public interface ITenantEntity
{
    string TenantId { get; set; }
}

/// <summary>A row with the four stamps (created_at/by, updated_at/by), set by the writes of Sql</summary>
public interface IAuditable
{
    DateTime? CreatedAt { get; set; }
    Guid? CreatedBy { get; set; }
    DateTime? UpdatedAt { get; set; }
    Guid? UpdatedBy { get; set; }
}

/// <summary>A row of a company without a uuid id or without stamps (balances, links, history)</summary>
public abstract class TenantEntity : ITenantEntity
{
    public string TenantId { get; set; } = "";
}

/// <summary>A record of a company: a UUID v7 id, unique in the company, and the stamps</summary>
public abstract class AuditedEntity : TenantEntity, IAuditable
{
    public Guid Id { get; set; }
    public DateTime? CreatedAt { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
}

/// <summary>A global record (users): a UUID v7 id and the stamps, no company</summary>
public abstract class GlobalAuditedEntity : IAuditable
{
    public Guid Id { get; set; }
    public DateTime? CreatedAt { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
}
