// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class SalesOrderPayment : AuditedEntity
{
    public Guid SalesOrderId { get; set; }
    public Guid PaymentMethodId { get; set; }
    public decimal Amount { get; set; }
    public short Installments { get; set; } = 1;
    public decimal? ReceivedAmount { get; set; }
    public string? AuthorizationCode { get; set; }
    public string? CardBrand { get; set; }
    public string? PixTxid { get; set; }
    public DateOnly? FirstDueDate { get; set; }
    public string? Notes { get; set; }
}
