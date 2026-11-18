// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class PaymentTerm : AuditedEntity
{
    public string Name { get; set; } = "";
    public string Installments { get; set; } = "[]";
    public bool Active { get; set; } = true;
}
