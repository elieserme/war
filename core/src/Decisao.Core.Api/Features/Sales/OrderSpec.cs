using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.Sales;

public static partial class SalesEndpoints
{
    public static readonly ResourceSpec OrderSpec = new()
    {
        Entity = "SalesOrder",
        Table = "sales_order",
        Permission = "sales",
        StoreJsonField = "storeId",
        ClientIds = true,
        Fields =
        [
            new("number", "number", ColumnKind.BigInt, Mode: FieldMode.ReadOnly),
            new("code", "code", ColumnKind.Text, Mode: FieldMode.ReadOnly),
            new("channel", "channel", ColumnKind.Text, Required: true, ExactFilter: true,
                Pattern: "counter|pos|mobile|phone|online|field|desktop", DefaultValue: "counter"),
            new("status", "status", ColumnKind.Text, ExactFilter: true,
                Pattern: "draft|quote|confirmed|completed|cancelled|expired", DefaultValue: "draft"),
            new("customerId", "customer_id", ColumnKind.Uuid),
            new("customerName", "customer_name", ColumnKind.Text, MaxLength: 255),
            new("customerDocument", "customer_document", ColumnKind.Text, Pattern: "[0-9]{11}|[0-9]{14}",
                PatternMessage: "Informe o CPF ou o CNPJ com 11 ou 14 dígitos."),
            new("storeId", "store_id", ColumnKind.Uuid, Required: true),
            new("warehouseId", "warehouse_id", ColumnKind.Uuid),
            new("sellerId", "seller_id", ColumnKind.Uuid),
            new("cashSessionId", "cash_session_id", ColumnKind.Uuid, Mode: FieldMode.ReadOnly),
            new("serviceOrderId", "service_order_id", ColumnKind.Uuid, Mode: FieldMode.ReadOnly),
            new("issueDate", "issue_date", ColumnKind.Date, DefaultToday: true),
            new("validUntil", "valid_until", ColumnKind.Date),
            new("deliveryDate", "delivery_date", ColumnKind.Date),
            new("paymentTermId", "payment_term_id", ColumnKind.Uuid),
            new("subtotal", "subtotal", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("discountPercent", "discount_percent", ColumnKind.Decimal, DecimalScale: 4, MinValue: 0m, MaxValue: 100m, DefaultValue: 0m),
            new("generalDiscountAmount", "general_discount_amount", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m, DefaultValue: 0m),
            new("discountAmount", "discount_amount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("freightAmount", "freight_amount", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m, DefaultValue: 0m),
            new("otherAmount", "other_amount", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m, DefaultValue: 0m),
            new("total", "total", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("totalCost", "total_cost", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m, ReadPermission: ProductsEndpoints.ViewCostPermission),
            new("returnedAmount", "returned_amount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("paidAmount", "paid_amount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("changeAmount", "change_amount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("shippingAddress", "shipping_address", ColumnKind.Json),
            new("notes", "notes", ColumnKind.Text, MaxLength: 5000),
            new("internalNotes", "internal_notes", ColumnKind.Text, MaxLength: 5000),
            new("approvedDiscountBy", "approved_discount_by", ColumnKind.Uuid, Mode: FieldMode.ReadOnly),
            new("confirmedAt", "confirmed_at", ColumnKind.Instant, Mode: FieldMode.ReadOnly),
            new("completedAt", "completed_at", ColumnKind.Instant, Mode: FieldMode.ReadOnly),
            new("cancelledAt", "cancelled_at", ColumnKind.Instant, Mode: FieldMode.ReadOnly),
            new("cancelReason", "cancel_reason", ColumnKind.Text, Mode: FieldMode.ReadOnly),
            new("offlineAt", "offline_at", ColumnKind.Instant),
            new("stockReview", "stock_review", ColumnKind.Bool, Mode: FieldMode.ReadOnly, DefaultValue: false),
            new("lateEntry", "late_entry", ColumnKind.Bool, Mode: FieldMode.ReadOnly, DefaultValue: false),
        ],
        Children =
        [
            new("items", "sales_order_item", "sales_order_id", "line, id",
            [
                new("line", "line", ColumnKind.SmallInt, Mode: FieldMode.ReadOnly, DefaultValue: (short)0),
                new("productId", "product_id", ColumnKind.Uuid, Required: true),
                new("description", "description", ColumnKind.Text, MaxLength: 255),
                new("unitCode", "unit_code", ColumnKind.Text, Mode: FieldMode.ReadOnly),
                new("quantity", "quantity", ColumnKind.Decimal, Required: true, DecimalScale: 4, MinValue: 0.0001m),
                new("returnedQuantity", "returned_quantity", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 4, DefaultValue: 0m),
                new("unitPrice", "unit_price", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m),
                new("discountPercent", "discount_percent", ColumnKind.Decimal, DecimalScale: 4, MinValue: 0m, MaxValue: 100m, DefaultValue: 0m),
                new("discountAmount", "discount_amount", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m, DefaultValue: 0m),
                new("apportionedDiscount", "apportioned_discount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
                new("total", "total", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
                new("unitCost", "unit_cost", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 4, DefaultValue: 0m, ReadPermission: ProductsEndpoints.ViewCostPermission),
                new("commissionPercent", "commission_percent", ColumnKind.Decimal, DecimalScale: 4, MinValue: 0m, MaxValue: 100m, DefaultValue: 0m),
                new("notes", "notes", ColumnKind.Text, MaxLength: 5000),
                new("lots", "lots", ColumnKind.Json, DefaultValue: "[]"),
            ]),
            new("payments", "sales_order_payment", "sales_order_id", "id",
            [
                new("paymentMethodId", "payment_method_id", ColumnKind.Uuid, Required: true),
                new("amount", "amount", ColumnKind.Decimal, Required: true, DecimalScale: 2, MinValue: 0.01m),
                new("installments", "installments", ColumnKind.SmallInt, Required: true, MinValue: 1, MaxValue: 48, DefaultValue: (short)1),
                new("receivedAmount", "received_amount", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m),
                new("authorizationCode", "authorization_code", ColumnKind.Text, MaxLength: 60),
                new("cardBrand", "card_brand", ColumnKind.Text, MaxLength: 30),
                new("pixTxid", "pix_txid", ColumnKind.Text, MaxLength: 100),
                new("firstDueDate", "first_due_date", ColumnKind.Date),
                new("notes", "notes", ColumnKind.Text, MaxLength: 1000),
            ])
        ],
        SearchJsonFields = ["code", "customerName", "customerDocument"],
        ExtraFilterParams = new HashSet<string>(StringComparer.Ordinal) { "dateFrom", "dateTo" },
        Hooks = new SalesOrderHooks()
    };
}
