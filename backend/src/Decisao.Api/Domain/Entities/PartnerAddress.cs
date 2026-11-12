// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class PartnerAddress : AuditedEntity
{
    public Guid PartnerId { get; set; }
    public string Kind { get; set; } = "main";
    public string? ZipCode { get; set; }
    public string Street { get; set; } = "";
    public string? Number { get; set; }
    public string? Complement { get; set; }
    public string? District { get; set; }
    public string City { get; set; } = "";
    public string? CityIbgeCode { get; set; }
    public string State { get; set; } = "";
    public string Country { get; set; } = "BR";
    public bool IsDefault { get; set; }
}
