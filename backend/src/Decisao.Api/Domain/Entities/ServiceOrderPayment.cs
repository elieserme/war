using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

/// <summary>A payment of the delivery of a service order (docs/11 §11.1), for the NF-e of the parts</summary>
public sealed class ServiceOrderPayment : AuditedEntity
{
    public Guid ServiceOrderId { get; set; }
    public Guid PaymentMethodId { get; set; }
    public decimal Amount { get; set; }
    public short Installments { get; set; } = 1;
    public decimal? ReceivedAmount { get; set; }
    public string? AuthorizationCode { get; set; }
    public string? CardBrand { get; set; }
    public string? PixTxid { get; set; }
    public DateOnly? FirstDueDate { get; set; }
    public string? Notes { get; set; }

    public PaymentMethod? Method { get; set; }
}
