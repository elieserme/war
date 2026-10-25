using Decisao.Api.Core;
using Decisao.Api.Finance;
using Decisao.Api.Registers;
using Decisao.Api.Stock;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Sales;

/// <summary>
/// A cash session of an operator in a store (03 §8): opened, moved by the cash sales,
/// withdrawals and supplies, and closed with the amount counted (04 §11.6).
/// </summary>
public sealed class CashSession : TenantModel
{
    public sealed class MethodTotal
    {
        public Guid PaymentMethodId { get; set; }
        public string? Name { get; set; }
        public string? Kind { get; set; }
        public decimal Amount { get; set; }
    }

    public Guid StoreId { get; set; }

    // The cash account the money is in
    public Guid FinancialAccountId { get; set; }

    public Guid OperatorId { get; set; }

    // open or closed
    public string Status { get; set; } = "open";

    public DateTimeOffset OpenedAt { get; set; } = Clock.Now();

    [Precision(15, 2)]
    public decimal OpeningAmount { get; set; } = 0.00m;

    public DateTimeOffset? ClosedAt { get; set; }

    [Precision(15, 2)]
    public decimal? ClosingAmountDeclared { get; set; }

    [Precision(15, 2)]
    public decimal? ClosingAmountExpected { get; set; }

    // declared - expected
    [Precision(15, 2)]
    public decimal? Difference { get; set; }

    // Totals of the sales by payment method
    [Jsonb]
    public List<MethodTotal>? ClosingSummary { get; set; }

    public string? Notes { get; set; }
}

/// <summary>
/// A sale (03 §8): draft, quote, confirmed (stock reserved), completed (stock out, money
/// in) or cancelled/expired (04 §11.3).
/// </summary>
public sealed class SalesOrder : TenantModel, IPresentable
{
    [ReadOnlyApi]
    public long? Number { get; set; }

    // PV-000001
    [ReadOnlyApi]
    public string? Code { get; set; }

    [NotNull, Pattern("counter|pos|mobile|phone|online|field")]
    public string? Channel { get; set; } = "counter";

    // On create draft (default) or quote; afterwards changed by the actions only
    [Pattern("draft|quote|confirmed|completed|cancelled|expired")]
    public string? Status { get; set; } = "draft";

    // null: the final consumer
    public Guid? CustomerId { get; set; }

    [Size(max: 255)]
    public string? CustomerName { get; set; }

    [Pattern("[0-9]{11}|[0-9]{14}", Message = "Informe o CPF ou o CNPJ com 11 ou 14 dígitos.")]
    public string? CustomerDocument { get; set; }

    [NotNull]
    public Guid? StoreId { get; set; }

    // The default warehouse of the store when not given
    public Guid? WarehouseId { get; set; }

    // The user who creates it when not given
    public Guid? SellerId { get; set; }

    [ReadOnlyApi]
    public Guid? CashSessionId { get; set; }

    // When the sale comes from a service order
    [ReadOnlyApi]
    public Guid? ServiceOrderId { get; set; }

    public DateOnly IssueDate { get; set; } = Clock.Today();

    // Of a quote: 15 days after it when not given
    public DateOnly? ValidUntil { get; set; }

    public DateOnly? DeliveryDate { get; set; }

    public Guid? PaymentTermId { get; set; }

    // Σ round2(quantity × unitPrice)
    [ReadOnlyApi, Precision(15, 2)]
    public decimal Subtotal { get; set; }

    // General discount in percent of the items' total; gives generalDiscountAmount when set
    [DecimalMin("0"), DecimalMax("100"), Digits(3, 4), Precision(7, 4)]
    public decimal? DiscountPercent { get; set; } = 0m;

    // General discount (beyond the items'), apportioned between them
    [DecimalMin("0"), Digits(13, 2), Precision(15, 2)]
    public decimal? GeneralDiscountAmount { get; set; } = 0m;

    // Σ discount of the items + general discount
    [ReadOnlyApi, Precision(15, 2)]
    public decimal DiscountAmount { get; set; }

    [NotNull, DecimalMin("0"), Digits(13, 2), Precision(15, 2)]
    public decimal? FreightAmount { get; set; } = 0m;

    [NotNull, DecimalMin("0"), Digits(13, 2), Precision(15, 2)]
    public decimal? OtherAmount { get; set; } = 0m;

    // subtotal − discountAmount + freightAmount + otherAmount
    [ReadOnlyApi, Precision(15, 2)]
    public decimal Total { get; set; }

    // Σ quantity × unitCost, for the margin; null in the answer without products.view_cost
    [ReadOnlyApi, Precision(15, 2)]
    public decimal? TotalCost { get; set; } = 0m;

    [ReadOnlyApi, Precision(15, 2)]
    public decimal PaidAmount { get; set; }

    [ReadOnlyApi, Precision(15, 2)]
    public decimal ChangeAmount { get; set; }

    [Jsonb]
    public Dictionary<string, string>? ShippingAddress { get; set; }

    // Printed on the document
    [Size(max: 5000)]
    public string? Notes { get; set; }

    [Size(max: 5000)]
    public string? InternalNotes { get; set; }

    [ReadOnlyApi]
    public Guid? ApprovedDiscountBy { get; set; }

    [ReadOnlyApi]
    public DateTimeOffset? ConfirmedAt { get; set; }

    [ReadOnlyApi]
    public DateTimeOffset? CompletedAt { get; set; }

    [ReadOnlyApi]
    public DateTimeOffset? CancelledAt { get; set; }

    [ReadOnlyApi]
    public string? CancelReason { get; set; }

    // On create: complete the sale in the same transaction with the payments (POS, mobile)
    [Transient, WriteOnlyApi]
    public bool? Complete { get; set; }

    [NotEmpty, Size(max: 500), Valid]
    public List<SalesOrderItem> Items { get; set; } = [];

    [Size(max: 20), Valid]
    public List<SalesOrderPayment> Payments { get; set; } = [];

    public void Prepare()
    {
        Items.Sort((a, b) => a.Line.CompareTo(b.Line));
        Payments.Sort((a, b) => a.Id.CompareTo(b.Id));
    }
}

public sealed class SalesOrderItem : ChildModel
{
    [ReadOnlyApi]
    public short Line { get; set; }

    [NotNull]
    public Guid? ProductId { get; set; }

    // Snapshot of the product name when blank
    [Size(max: 255)]
    public string? Description { get; set; }

    [ReadOnlyApi]
    public string? UnitCode { get; set; }

    [NotNull, DecimalMin("0", false), Digits(11, 4), Precision(15, 4)]
    public decimal? Quantity { get; set; }

    // The current price of the product (the promotion while it runs) when not given
    [DecimalMin("0"), Digits(13, 2), Precision(15, 2)]
    public decimal? UnitPrice { get; set; }

    // Gives discountAmount when set
    [DecimalMin("0"), DecimalMax("100"), Digits(3, 4), Precision(7, 4)]
    public decimal? DiscountPercent { get; set; } = 0m;

    [DecimalMin("0"), Digits(13, 2), Precision(15, 2)]
    public decimal? DiscountAmount { get; set; } = 0m;

    // Share of the general discount of the order (04 §11.1)
    [ReadOnlyApi, Precision(15, 2)]
    public decimal ApportionedDiscount { get; set; }

    // round2(quantity × unitPrice) − discountAmount
    [ReadOnlyApi, Precision(15, 2)]
    public decimal Total { get; set; }

    // Average cost when the sale was completed
    [ReadOnlyApi, Precision(15, 4)]
    public decimal? UnitCost { get; set; } = 0m;

    [DecimalMin("0"), DecimalMax("100"), Digits(3, 4), Precision(7, 4)]
    public decimal CommissionPercent { get; set; }

    [Size(max: 5000)]
    public string? Notes { get; set; }
}

public sealed class SalesOrderPayment : ChildModel
{
    [NotNull]
    public Guid? PaymentMethodId { get; set; }

    [NotNull, DecimalMin("0", false), Digits(13, 2), Precision(15, 2)]
    public decimal? Amount { get; set; }

    [NotNull, Min(1), Max(48)]
    public short? Installments { get; set; } = 1;

    // Cash handed over: the change is receivedAmount - amount
    [DecimalMin("0"), Digits(13, 2), Precision(15, 2)]
    public decimal? ReceivedAmount { get; set; }

    [Size(max: 60)]
    public string? AuthorizationCode { get; set; }

    [Size(max: 30)]
    public string? CardBrand { get; set; }

    [Size(max: 100)]
    public string? PixTxid { get; set; }

    // First due date of a receivable (store credit, bank slip); 30 days after the sale when not given
    public DateOnly? FirstDueDate { get; set; }

    [Size(max: 1000)]
    public string? Notes { get; set; }
}

public static class SalesSchema
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<CashSession>(e =>
        {
            e.HasIndex(s => new { s.OperatorId, s.Status });
            e.HasIndex(s => new { s.TenantId, s.OperatorId, s.StoreId }).IsUnique().HasFilter("status = 'open'")
                .HasDatabaseName("uq_cash_session_open");
            e.Property(s => s.Status).HasMaxLength(10);
            e.Property(s => s.Notes).HasMaxLength(5000);
            e.References<CashSession, Store>(nameof(CashSession.StoreId));
            e.References<CashSession, FinancialAccount>(nameof(CashSession.FinancialAccountId));
        });
        model.Entity<SalesOrder>(e =>
        {
            e.UniqueInTenant(nameof(SalesOrder.Number));
            e.Property(o => o.Number).IsRequired();
            e.Property(o => o.Code).HasMaxLength(30).IsRequired();
            e.Property(o => o.Channel).HasMaxLength(10).IsRequired();
            e.Property(o => o.Status).HasMaxLength(20).IsRequired();
            e.Property(o => o.CustomerDocument).HasMaxLength(14);
            e.Property(o => o.WarehouseId).IsRequired();
            e.Property(o => o.DiscountPercent).IsRequired();
            e.Property(o => o.GeneralDiscountAmount).IsRequired();
            e.Property(o => o.TotalCost).IsRequired();
            e.Property(o => o.CancelReason).HasMaxLength(1000);
            e.HasIndex(o => o.CustomerId);
            e.HasIndex(o => o.IssueDate).IsDescending();
            e.HasIndex(o => o.Status);
            e.HasIndex(o => o.SellerId);
            e.HasIndex(o => o.CashSessionId);
            e.References<SalesOrder, Partner>(nameof(SalesOrder.CustomerId));
            e.References<SalesOrder, Store>(nameof(SalesOrder.StoreId));
            e.References<SalesOrder, Warehouse>(nameof(SalesOrder.WarehouseId));
            e.References<SalesOrder, CashSession>(nameof(SalesOrder.CashSessionId));
            e.References<SalesOrder, PaymentTerm>(nameof(SalesOrder.PaymentTermId));
            e.Children(o => o.Items, "SalesOrderId");
            e.Children(o => o.Payments, "SalesOrderId");
        });
        model.Entity<SalesOrderItem>(e =>
        {
            e.HasIndex(i => i.ProductId);
            e.Property(i => i.Description).IsRequired();
            e.Property(i => i.UnitCode).HasMaxLength(10);
            e.Property(i => i.UnitPrice).IsRequired();
            e.Property(i => i.DiscountPercent).IsRequired();
            e.Property(i => i.DiscountAmount).IsRequired();
            e.Property(i => i.UnitCost).IsRequired();
            e.References<SalesOrderItem, Product>(nameof(SalesOrderItem.ProductId));
        });
        model.Entity<SalesOrderPayment>(e =>
        {
            e.Property(p => p.Installments).IsRequired();
            e.References<SalesOrderPayment, PaymentMethod>(nameof(SalesOrderPayment.PaymentMethodId));
        });
    }
}
