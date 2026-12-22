// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class Store : AuditedEntity
{
    public string Name { get; set; } = "";
    public string? Cnpj { get; set; }
    public string? OpeningHours { get; set; }
    public string? StateRegistration { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? ZipCode { get; set; }
    public string? Street { get; set; }
    public string? Number { get; set; }
    public string? Complement { get; set; }
    public string? District { get; set; }
    public string? City { get; set; }
    public string? CityIbgeCode { get; set; }
    public string? State { get; set; }
    public string? ImagePath { get; set; }
    public bool IsHeadquarters { get; set; }
}
