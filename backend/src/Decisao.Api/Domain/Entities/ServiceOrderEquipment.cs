// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class ServiceOrderEquipment : AuditedEntity
{
    public Guid ServiceOrderId { get; set; }
    public string EquipmentType { get; set; } = "";
    public string? Brand { get; set; }
    public string? Model { get; set; }
    public string? SerialNumber { get; set; }
    public string? Imei { get; set; }
    public string? Accessories { get; set; }
    public string? Condition { get; set; }
    public string? PasswordHint { get; set; }
    public string? Notes { get; set; }
}
