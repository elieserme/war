using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    public static readonly ResourceSpec OrderSpec = new()
    {
        Entity = "ServiceOrder",
        Table = "service_order",
        Permission = "service_orders",
        StoreJsonField = "storeId",
        ClientIds = true,
        Fields =
        [
            new("number", "number", ColumnKind.BigInt, Mode: FieldMode.ReadOnly),
            new("code", "code", ColumnKind.Text, Mode: FieldMode.ReadOnly),
            new("status", "status", ColumnKind.Text, Mode: FieldMode.ReadOnly, ExactFilter: true, DefaultValue: "open"),
            new("priority", "priority", ColumnKind.Text, Required: true, ExactFilter: true, Pattern: "low|normal|high|urgent", DefaultValue: "normal"),
            new("customerId", "customer_id", ColumnKind.Uuid, Required: true),
            new("contactName", "contact_name", ColumnKind.Text, MaxLength: 255),
            new("contactPhone", "contact_phone", ColumnKind.Text, MaxLength: 20),
            new("storeId", "store_id", ColumnKind.Uuid, Required: true),
            new("warehouseId", "warehouse_id", ColumnKind.Uuid),
            new("technicianId", "technician_id", ColumnKind.Uuid),
            new("attendantId", "attendant_id", ColumnKind.Uuid),
            new("serviceLocation", "service_location", ColumnKind.Text, Required: true, ExactFilter: true, Pattern: "in_store|on_site|remote", DefaultValue: "in_store"),
            new("serviceAddress", "service_address", ColumnKind.Json),
            new("openedAt", "opened_at", ColumnKind.Instant, Mode: FieldMode.ReadOnly),
            new("promisedAt", "promised_at", ColumnKind.Instant),
            new("startedAt", "started_at", ColumnKind.Instant, Mode: FieldMode.ReadOnly),
            new("completedAt", "completed_at", ColumnKind.Instant, Mode: FieldMode.ReadOnly),
            new("deliveredAt", "delivered_at", ColumnKind.Instant, Mode: FieldMode.ReadOnly),
            new("cancelledAt", "cancelled_at", ColumnKind.Instant, Mode: FieldMode.ReadOnly),
            new("cancelReason", "cancel_reason", ColumnKind.Text, Mode: FieldMode.ReadOnly),
            new("offlineAt", "offline_at", ColumnKind.Instant),
            new("reportedIssue", "reported_issue", ColumnKind.Text, NotBlank: true, MaxLength: 5000),
            new("diagnosis", "diagnosis", ColumnKind.Text, MaxLength: 5000),
            new("solution", "solution", ColumnKind.Text, MaxLength: 5000),
            new("internalNotes", "internal_notes", ColumnKind.Text, MaxLength: 5000),
            new("customerNotes", "customer_notes", ColumnKind.Text, MaxLength: 5000),
            new("approvalStatus", "approval_status", ColumnKind.Text, Mode: FieldMode.ReadOnly),
            new("approvedAt", "approved_at", ColumnKind.Instant, Mode: FieldMode.ReadOnly),
            new("approvedByName", "approved_by_name", ColumnKind.Text, Mode: FieldMode.ReadOnly),
            new("approvalChannel", "approval_channel", ColumnKind.Text, Mode: FieldMode.ReadOnly),
            new("warrantyDays", "warranty_days", ColumnKind.Int, MinValue: 0, MaxValue: 3650, DefaultValue: 90),
            new("warrantyUntil", "warranty_until", ColumnKind.Date, Mode: FieldMode.ReadOnly),
            new("subtotalProducts", "subtotal_products", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("subtotalServices", "subtotal_services", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("discountAmount", "discount_amount", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m, DefaultValue: 0m),
            new("otherAmount", "other_amount", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m, DefaultValue: 0m),
            new("total", "total", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("paidAmount", "paid_amount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("stockReserved", "stock_reserved", ColumnKind.Bool, Mode: FieldMode.ReadOnly, DefaultValue: false),
            new("customerSignaturePath", "customer_signature_path", ColumnKind.Text, Mode: FieldMode.ReadOnly),
            new("technicianSignaturePath", "technician_signature_path", ColumnKind.Text, Mode: FieldMode.ReadOnly),
            new("salesOrderId", "sales_order_id", ColumnKind.Uuid, Mode: FieldMode.ReadOnly),
            new("paymentTermId", "payment_term_id", ColumnKind.Uuid),
        ],
        Children =
        [
            new("equipments", "service_order_equipment", "service_order_id", "id",
            [
                new("equipmentType", "equipment_type", ColumnKind.Text, NotBlank: true, MaxLength: 100),
                new("brand", "brand", ColumnKind.Text, MaxLength: 100),
                new("model", "model", ColumnKind.Text, MaxLength: 100),
                new("serialNumber", "serial_number", ColumnKind.Text, MaxLength: 100),
                new("imei", "imei", ColumnKind.Text, MaxLength: 20),
                new("accessories", "accessories", ColumnKind.Text, MaxLength: 1000),
                new("condition", "condition", ColumnKind.Text, MaxLength: 1000),
                new("passwordHint", "password_hint", ColumnKind.Text, MaxLength: 255),
                new("notes", "notes", ColumnKind.Text, MaxLength: 5000),
            ]),
            new("items", "service_order_item", "service_order_id", "line, id",
            [
                new("line", "line", ColumnKind.SmallInt, Mode: FieldMode.ReadOnly, DefaultValue: (short)0),
                new("kind", "kind", ColumnKind.Text, Mode: FieldMode.ReadOnly, DefaultValue: "product"),
                new("productId", "product_id", ColumnKind.Uuid, Required: true),
                new("description", "description", ColumnKind.Text, MaxLength: 255),
                new("serviceCode", "service_code", ColumnKind.Text, Mode: FieldMode.ReadOnly),
                new("quantity", "quantity", ColumnKind.Decimal, Required: true, DecimalScale: 4, MinValue: 0.0001m),
                new("unitPrice", "unit_price", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m),
                new("discountAmount", "discount_amount", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m, DefaultValue: 0m),
                new("total", "total", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
                new("unitCost", "unit_cost", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 4, DefaultValue: 0m, ReadPermission: ProductsEndpoints.ViewCostPermission),
                new("technicianId", "technician_id", ColumnKind.Uuid),
                new("stockApplied", "stock_applied", ColumnKind.Bool, Mode: FieldMode.ReadOnly, DefaultValue: false),
                new("lots", "lots", ColumnKind.Json, DefaultValue: "[]"),
            ]),
            new("answers", "service_order_answer", "service_order_id", "line, id",
            [
                new("line", "line", ColumnKind.SmallInt, Mode: FieldMode.ReadOnly, DefaultValue: (short)0),
                new("questionId", "question_id", ColumnKind.Uuid, Required: true),
                new("question", "question", ColumnKind.Text, Mode: FieldMode.ReadOnly, DefaultValue: ""),
                new("answerType", "answer_type", ColumnKind.Text, Mode: FieldMode.ReadOnly, DefaultValue: "text"),
                new("answer", "answer", ColumnKind.Text, MaxLength: 2000),
            ])
        ],
        SearchJsonFields = [],
        ExtraFilterParams = new HashSet<string>(StringComparer.Ordinal) { "q", "openedFrom", "openedTo", "promisedFrom", "promisedTo", "overdue" },
        Hooks = new ServiceOrderHooks()
    };
}
