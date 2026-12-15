// Generated from the Go API migrations (api/db/migrations); the shape of the table.

namespace Decisao.Api.Domain.Entities;

public sealed class Plan
{
    public Guid Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public decimal Price { get; set; }
    public int? MaxUsers { get; set; }
    public int? MaxStores { get; set; }

    /// <summary>Notas a month (NF-e, NFS-e and events); null: no limit</summary>
    public int? MaxFiscalDocuments { get; set; }
    public bool Active { get; set; } = true;
    public bool Public { get; set; } = true;
    public bool IsDefault { get; set; } = false;
    public int SortOrder { get; set; } = 0;
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}
