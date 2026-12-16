using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Purchases;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.ServiceOrders;

public sealed record AssignTechnicianRequest(Guid? TechnicianId);

public sealed record ChangeStatusRequest(
    [property: Required] string Status,
    [property: StringLength(500)] string? Notes);

public sealed record ServiceOrderApprovalRequest(
    bool Approved,
    [property: StringLength(255)] string? ApprovedByName,
    [property: StringLength(30)] string? ApprovalChannel,
    [property: StringLength(500)] string? Notes);

public sealed record DeliverPaymentInput(
    [property: Required] Guid? PaymentMethodId,
    [property: Required] decimal? Amount,
    short Installments = 1,
    DateOnly? FirstDueDate = null);

public sealed record DeliverServiceOrderRequest(
    DeliverPaymentInput[]? Payments,
    [property: StringLength(500)] string? Notes);

public sealed record BoardColumnResponse(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("orders")] JsonArray Orders);

/// <summary>
/// Port of api/internal/serviceorders: ServiceOrder (/v1/service-orders) + ServiceOrderQuestion (/v1/service-order-questions).
/// </summary>
public static class ServiceOrdersEndpoints
{
    private static readonly string[] BoardStatuses =
        ["open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts", "completed"];

    private static readonly string[] EditableStatuses =
        ["open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts"];

    public static string[] AllowedTransitions(string from) => from switch
    {
        "open" => ["diagnosing", "in_progress", "cancelled"],
        "diagnosing" => ["awaiting_approval", "in_progress", "cancelled"],
        "awaiting_approval" => ["cancelled"],
        "approved" => ["in_progress", "cancelled"],
        "in_progress" => ["awaiting_parts", "cancelled"],
        "awaiting_parts" => ["in_progress", "cancelled"],
        "completed" => ["in_progress", "cancelled"],
        _ => []
    };

    public static readonly ResourceSpec QuestionSpec = new()
    {
        Entity = "ServiceOrderQuestion",
        Table = "service_order_question",
        Permission = "service_order_questions",
        Fields =
        [
            new("question", "question", ColumnKind.Text, NotBlank: true, MaxLength: 500),
            new("answerType", "answer_type", ColumnKind.Text, Required: true, ExactFilter: true, Pattern: "text|yes_no|choice", DefaultValue: "text"),
            new("options", "options", ColumnKind.TextList, MaxLength: 100, DefaultValue: Array.Empty<string>()),
            new("required", "required", ColumnKind.Bool, DefaultValue: false),
            new("position", "position", ColumnKind.SmallInt, MinValue: 0, MaxValue: 9999, DefaultValue: (short)0),
            new("active", "active", ColumnKind.Bool, DefaultValue: true),
        ],
        SearchJsonFields = ["question"],
        Hooks = new QuestionHooks()
    };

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
                new("unitCost", "unit_cost", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 4, DefaultValue: 0m),
                new("technicianId", "technician_id", ColumnKind.Uuid),
                new("stockApplied", "stock_applied", ColumnKind.Bool, Mode: FieldMode.ReadOnly, DefaultValue: false),
                new("lots", "lots", ColumnKind.Json, DefaultValue: "[]"),
            ]),
            new("answers", "service_order_answer", "service_order_id", "line, id",
            [
                new("line", "line", ColumnKind.SmallInt, Mode: FieldMode.ReadOnly, DefaultValue: (short)0),
                new("questionId", "question_id", ColumnKind.Uuid, Required: true),
                new("question", "question", ColumnKind.Text, Mode: FieldMode.ReadOnly),
                new("answerType", "answer_type", ColumnKind.Text, Mode: FieldMode.ReadOnly, DefaultValue: "text"),
                new("answer", "answer", ColumnKind.Text, NotBlank: true, MaxLength: 2000),
            ])
        ],
        SearchJsonFields = ["code", "reportedIssue", "contactName"],
        Hooks = new ServiceOrderHooks()
    };

    public static void MapServiceOrdersEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/v1/service-orders/board", GetBoardAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Get Kanban board of active service orders grouped by status");

        routes.MapPost("/v1/service-orders/{id:guid}/assign", AssignAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Assign a technician to a service order");

        routes.MapPost("/v1/service-orders/{id:guid}/status", MoveStatusAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Move service order to next valid workflow status");

        routes.MapPost("/v1/service-orders/{id:guid}/approval", ApproveAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Record customer approval or rejection of service order quote");

        routes.MapPost("/v1/service-orders/{id:guid}/complete", CompleteAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Complete service order: consume parts from stock and compute warranty");

        routes.MapPost("/v1/service-orders/{id:guid}/deliver", DeliverAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Deliver completed service order and post payments/receivables");

        routes.MapPost("/v1/service-orders/{id:guid}/cancel", CancelAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Cancel service order and release/return parts");

        routes.MapCrudResource("/v1/service-orders", OrderSpec, "ServiceOrders");
        routes.MapCrudResource("/v1/service-order-questions", QuestionSpec, "ServiceOrderQuestions");
    }

    private static async Task<IResult> GetBoardAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.read", ct);

        var records = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var cols = "id, " + string.Join(", ", OrderSpec.Fields.Select(f => f.SqlColumn));
            var qb = new SqlQueryBuilder($"select {cols} from service_order where tenant_id = ").Bind(caller.CompanyId)
                .Push(" and status = any(").Bind(BoardStatuses).Push(")");
            if (caller.HasStoreRestriction)
                qb.Push(" and store_id = any(").Bind(caller.Access.StoreIds).Push(")");
            if (!caller.Can("service_orders.view_all"))
                qb.Push(" and (technician_id = ").Bind(caller.UserId).Push(" or attendant_id = ").Bind(caller.UserId).Push(")");
            qb.Push(" order by opened_at desc, id desc limit 200");

            await using var cmd = qb.BuildCommand(conn);
            var rows = await GenericCrudEngine.ReadRecordsAsync(cmd, OrderSpec, token);
            await GenericCrudEngine.LoadChildrenAsync(conn, caller.CompanyId, rows, token);
            return rows;
        }, ct);

        var columns = new List<BoardColumnResponse>(BoardStatuses.Length);
        foreach (var st in BoardStatuses)
        {
            var arr = new JsonArray();
            foreach (var r in records.Where(x => x.GetString("status") == st))
                arr.Add((JsonNode)GenericCrudEngine.PresentRecord(caller, r, ctx.RequestServices));
            columns.Add(new BoardColumnResponse(st, arr.Count, arr));
        }

        return Results.Ok(columns.ToArray());
    }

    private static async Task<IResult> AssignAsync(HttpContext ctx, Guid id, AssignTechnicianRequest req, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.assign", ct);
        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(existing.GetGuid("storeId"));
        GenericCrudEngine.RequireEditableStatus(existing, EditableStatuses);

        var updated = existing.Clone();
        updated.Set("technicianId", req.TechnicianId);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, updated, ctx.RequestServices).ToJsonString(), "application/json");
    }

    private static async Task<IResult> MoveStatusAsync(HttpContext ctx, Guid id, ChangeStatusRequest req, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.update", ct);
        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(existing.GetGuid("storeId"));
        var from = existing.GetString("status") ?? string.Empty;
        var to = req.Status.Trim();
        if (!AllowedTransitions(from).Contains(to, StringComparer.Ordinal))
            throw GenericCrudEngine.InvalidDocumentStatus(from, $"mover para {to}");

        var updated = existing.Clone();
        var warehouseId = updated.GetGuid("warehouseId")!.Value;

        if (to == "in_progress" && !updated.GetBool("stockReserved"))
        {
            var partLines = ExtractPartLines(updated, onlyNotApplied: true);
            await StockService.ReserveAsync(tx, warehouseId, partLines, ct);
            updated.Set("stockReserved", true);
            if (updated.GetInstant("startedAt") is null)
                updated.Set("startedAt", tx.Now);
        }
        else if (to == "awaiting_approval")
        {
            updated.Set("approvalStatus", "pending");
        }
        else if (to == "cancelled")
        {
            await ReleaseOrReturnPartsAsync(tx, updated, $"Cancelamento de {updated.GetString("code")}", ct);
            updated.Set("cancelledAt", tx.Now);
            updated.Set("cancelReason", req.Notes?.Trim());
        }

        updated.Set("status", to);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, updated, ctx.RequestServices).ToJsonString(), "application/json");
    }

    private static async Task<IResult> ApproveAsync(HttpContext ctx, Guid id, ServiceOrderApprovalRequest req, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.update", ct);
        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(existing.GetGuid("storeId"));
        var status = existing.GetString("status") ?? string.Empty;
        if (status is not ("diagnosing" or "awaiting_approval"))
            throw GenericCrudEngine.InvalidDocumentStatus(status, "registrar aprovação");

        var updated = existing.Clone();
        updated.Set("approvalStatus", req.Approved ? "approved" : "rejected");
        updated.Set("approvedAt", tx.Now);
        updated.Set("approvedByName", req.ApprovedByName?.Trim());
        updated.Set("approvalChannel", req.ApprovalChannel?.Trim());
        updated.Set("status", req.Approved ? "approved" : "cancelled");
        if (!req.Approved)
        {
            updated.Set("cancelledAt", tx.Now);
            updated.Set("cancelReason", req.Notes?.Trim() ?? "Orçamento recusado pelo cliente");
        }

        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, updated, ctx.RequestServices).ToJsonString(), "application/json");
    }

    private static async Task<IResult> CompleteAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.complete", ct);
        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(existing.GetGuid("storeId"));
        var status = existing.GetString("status") ?? string.Empty;
        if (!EditableStatuses.Contains(status, StringComparer.Ordinal))
            throw GenericCrudEngine.InvalidDocumentStatus(status, "concluir");

        var updated = existing.Clone();
        var warehouseId = updated.GetGuid("warehouseId")!.Value;
        var itemSpec = OrderSpec.Children[1];

        var unappliedParts = new List<(ChildRow Row, StockLine Line)>();
        foreach (var row in updated.Children[1])
        {
            if (row.Get(itemSpec, "kind") as string == "product" && row.Get(itemSpec, "stockApplied") is not true)
                unappliedParts.Add((row, new StockLine((Guid)row.Get(itemSpec, "productId")!, (decimal)row.Get(itemSpec, "quantity")!)));
        }

        if (updated.GetBool("stockReserved"))
        {
            await StockService.ReleaseAsync(tx, warehouseId, unappliedParts.Select(x => x.Line).ToArray(), ct);
            updated.Set("stockReserved", false);
        }

        if (unappliedParts.Count > 0)
        {
            var moved = await StockService.MoveLinesAsync(
                tx, warehouseId, StockService.DirectionOut,
                new StockMoveSource("service_order", "service_order", id),
                unappliedParts.Select(x => x.Line).ToArray(),
                allowNegative: false,
                ct);

            for (var i = 0; i < unappliedParts.Count; i++)
            {
                unappliedParts[i].Row.Set(itemSpec, "unitCost", moved[i]?.UnitCost ?? 0m);
                unappliedParts[i].Row.Set(itemSpec, "stockApplied", true);
            }
        }

        var warrantyDays = (int)(updated.Get("warrantyDays") ?? 90);
        updated.Set("status", "completed");
        updated.Set("completedAt", tx.Now);
        updated.Set("warrantyUntil", DateOnly.FromDateTime(tx.Now.UtcDateTime).AddDays(warrantyDays));

        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, updated, ctx.RequestServices).ToJsonString(), "application/json");
    }

    private static async Task<IResult> DeliverAsync(HttpContext ctx, Guid id, DeliverServiceOrderRequest? req, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.complete", ct);
        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(existing.GetGuid("storeId"));
        var status = existing.GetString("status") ?? string.Empty;
        if (status != "completed")
            throw GenericCrudEngine.InvalidDocumentStatus(status, "entregar");

        var updated = existing.Clone();
        var total = updated.GetDecimal("total");
        var code = updated.GetString("code") ?? id.ToString();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var serviceCategory = await FinanceLedgerService.FindSystemCategoryAsync(tx, "1.02", ct);
        var paidSum = 0m;

        if (req?.Payments is { Length: > 0 })
        {
            foreach (var p in req.Payments)
            {
                if (p.PaymentMethodId is null || p.Amount is null || p.Amount <= 0m)
                    throw ProblemException.Invalid("payments", "Pagamento inválido.");

                Guid? accountId;
                bool generatesReceivable;
                await using (var pmCmd = tx.CreateCommand("select financial_account_id, generates_receivable from payment_method where tenant_id = $1 and id = $2"))
                {
                    pmCmd.Parameters.AddWithValue(caller.CompanyId);
                    pmCmd.Parameters.AddWithValue(p.PaymentMethodId.Value);
                    await using var r = await pmCmd.ExecuteReaderAsync(ct);
                    if (!await r.ReadAsync(ct)) throw ProblemException.Invalid("payments", "Forma de pagamento não encontrada.");
                    accountId = r.IsDBNull(0) ? null : r.GetGuid(0);
                    generatesReceivable = r.GetBoolean(1);
                }

                paidSum += FinanceLedgerService.Scale2(p.Amount.Value);

                if (generatesReceivable && serviceCategory.HasValue)
                {
                    var insts = FinanceLedgerService.SplitEqualInstallments(p.FirstDueDate ?? today.AddDays(30), p.Installments, p.Amount.Value, p.PaymentMethodId);
                    await FinanceLedgerService.CreateTitleAsync(tx, new TitleCreateRequest(
                        "receivable", updated.GetGuid("customerId"), $"OS {code}", serviceCategory.Value,
                        updated.GetGuid("storeId"), today, p.Amount.Value, "service_order", id, code, insts), ct);
                }
                else if (accountId.HasValue)
                {
                    await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                        accountId.Value, FinanceLedgerService.Credit, p.Amount.Value, "service_order", $"OS {code}",
                        today, serviceCategory, PartnerId: updated.GetGuid("customerId")), ct);
                }
            }
        }
        else if (total > 0m && serviceCategory.HasValue)
        {
            var insts = await FinanceLedgerService.BuildInstallmentsFromTermAsync(tx, updated.GetGuid("paymentTermId"), today, total, ct);
            await FinanceLedgerService.CreateTitleAsync(tx, new TitleCreateRequest(
                "receivable", updated.GetGuid("customerId"), $"OS {code}", serviceCategory.Value,
                updated.GetGuid("storeId"), today, total, "service_order", id, code, insts), ct);
        }

        updated.Set("paidAmount", FinanceLedgerService.Scale2(paidSum));
        updated.Set("status", "delivered");
        updated.Set("deliveredAt", tx.Now);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, updated, ctx.RequestServices).ToJsonString(), "application/json");
    }

    private static async Task<IResult> CancelAsync(HttpContext ctx, Guid id, ReasonRequest req, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.cancel", ct);
        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(existing.GetGuid("storeId"));
        var status = existing.GetString("status") ?? string.Empty;
        if (status is "delivered" or "cancelled")
            throw GenericCrudEngine.InvalidDocumentStatus(status, "cancelar");

        var updated = existing.Clone();
        await ReleaseOrReturnPartsAsync(tx, updated, req.Reason.Trim(), ct);
        updated.Set("status", "cancelled");
        updated.Set("cancelledAt", tx.Now);
        updated.Set("cancelReason", req.Reason.Trim());
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, updated, ctx.RequestServices).ToJsonString(), "application/json");
    }

    private static StockLine[] ExtractPartLines(CrudRecord order, bool onlyNotApplied)
    {
        var itemSpec = OrderSpec.Children[1];
        return order.Children[1]
            .Where(r => r.Get(itemSpec, "kind") as string == "product" && (!onlyNotApplied || r.Get(itemSpec, "stockApplied") is not true))
            .Select(r => new StockLine((Guid)r.Get(itemSpec, "productId")!, (decimal)r.Get(itemSpec, "quantity")!))
            .ToArray();
    }

    private static async Task ReleaseOrReturnPartsAsync(DbWriteTx tx, CrudRecord order, string reason, CancellationToken ct)
    {
        var warehouseId = order.GetGuid("warehouseId")!.Value;
        var itemSpec = OrderSpec.Children[1];

        if (order.GetBool("stockReserved"))
        {
            await StockService.ReleaseAsync(tx, warehouseId, ExtractPartLines(order, onlyNotApplied: true), ct);
            order.Set("stockReserved", false);
        }

        var appliedRows = order.Children[1]
            .Where(r => r.Get(itemSpec, "kind") as string == "product" && r.Get(itemSpec, "stockApplied") is true)
            .ToList();

        if (appliedRows.Count > 0)
        {
            var returnLines = appliedRows.Select(r => new StockLine(
                (Guid)r.Get(itemSpec, "productId")!,
                (decimal)r.Get(itemSpec, "quantity")!,
                (decimal?)r.Get(itemSpec, "unitCost"),
                $"Estorno OS: {reason}")).ToArray();

            await StockService.MoveLinesAsync(
                tx, warehouseId, StockService.DirectionIn,
                new StockMoveSource("reversal", "service_order", order.Id), returnLines, allowNegative: true, ct);

            foreach (var r in appliedRows) r.Set(itemSpec, "stockApplied", false);
        }
    }

    private sealed class QuestionHooks : IResourceHooks
    {
        public Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            record.Set("question", (record.GetString("question") ?? string.Empty).Trim());
            var type = record.GetString("answerType") ?? "text";
            if (type != "choice")
            {
                record.Set("options", Array.Empty<string>());
                return Task.CompletedTask;
            }

            var raw = record.Get("options") as string[] ?? [];
            var clean = new List<string>();
            foreach (var opt in raw)
            {
                var t = opt.Trim();
                if (t.Length == 0) continue;
                if (clean.Any(x => x.Equals(t, StringComparison.OrdinalIgnoreCase)))
                    throw ProblemException.Invalid("options", $"A opção \"{t}\" está repetida.");
                clean.Add(t);
            }

            if (clean.Count < 2 || clean.Count > 20)
                throw ProblemException.Invalid("options", "Uma pergunta de escolha tem de 2 a 20 opções.");

            record.Set("options", clean.ToArray());
            return Task.CompletedTask;
        }
    }

    private sealed class ServiceOrderHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            if (existing is not null)
            {
                GenericCrudEngine.RequireEditableStatus(existing, EditableStatuses);
            }
            else if (record.Get("number") is null)
            {
                var (num, code) = await tx.NextDocumentNumberAsync("service_order", ct);
                record.Set("number", num);
                record.Set("code", code);
                record.Set("status", "open");
                record.Set("openedAt", record.GetInstant("offlineAt") ?? tx.Now);
            }

            if (record.GetGuid("attendantId") is null)
                record.Set("attendantId", caller.UserId);

            var customerId = record.GetGuid("customerId");
            if (customerId is null || !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, PartnersEndpoints.PartnerSpec, customerId.Value, ct))
                throw ProblemException.Invalid("customerId", "Cliente não encontrado.");

            var storeId = record.GetGuid("storeId")!.Value;
            if (!await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.StoreSpec, storeId, ct))
                throw ProblemException.Invalid("storeId", "Loja não encontrada.");

            var whId = record.GetGuid("warehouseId");
            if (whId is null)
            {
                await using var defCmd = tx.CreateCommand("select id from warehouse where tenant_id = $1 and store_id = $2 and is_default order by id limit 1");
                defCmd.Parameters.AddWithValue(tx.TenantId);
                defCmd.Parameters.AddWithValue(storeId);
                if (await defCmd.ExecuteScalarAsync(ct) is not Guid defWh)
                    throw ProblemException.Invalid("warehouseId", "A loja não tem depósito padrão.");
                record.Set("warehouseId", defWh);
            }
            else
            {
                await StockService.RequireWarehouseAsync(tx, whId, "warehouseId", ct);
            }

            // Compute product & service item subtotals
            var itemSpec = OrderSpec.Children[1];
            var subProducts = 0m;
            var subServices = 0m;
            for (var i = 0; i < record.Children[1].Count; i++)
            {
                var row = record.Children[1][i];
                row.Set(itemSpec, "line", (short)(i + 1));
                var pid = (Guid)row.Get(itemSpec, "productId")!;
                string pName, pKind;
                decimal salePrice;
                string? svcCode;

                await using (var pCmd = tx.CreateCommand("select name, kind, sale_price, service_code from product where tenant_id = $1 and id = $2"))
                {
                    pCmd.Parameters.AddWithValue(tx.TenantId);
                    pCmd.Parameters.AddWithValue(pid);
                    await using var r = await pCmd.ExecuteReaderAsync(ct);
                    if (!await r.ReadAsync(ct))
                        throw ProblemException.Invalid($"items[{i}].productId", "Produto/serviço não encontrado.");
                    pName = r.GetString(0);
                    pKind = r.GetString(1);
                    salePrice = r.GetDecimal(2);
                    svcCode = r.IsDBNull(3) ? null : r.GetString(3);
                }

                row.Set(itemSpec, "kind", pKind);
                row.Set(itemSpec, "serviceCode", svcCode);
                if (string.IsNullOrWhiteSpace(row.Get(itemSpec, "description") as string))
                    row.Set(itemSpec, "description", pName);

                var qty = (decimal)row.Get(itemSpec, "quantity")!;
                var price = row.Get(itemSpec, "unitPrice") as decimal? ?? salePrice;
                row.Set(itemSpec, "unitPrice", FinanceLedgerService.Scale2(price));

                var gross = FinanceLedgerService.Scale2(qty * price);
                var disc = (decimal)(row.Get(itemSpec, "discountAmount") ?? 0m);
                if (disc > gross)
                    throw ProblemException.Invalid($"items[{i}].discountAmount", "O desconto não pode ser maior que o valor do item.");

                var lineTotal = FinanceLedgerService.Scale2(gross - disc);
                row.Set(itemSpec, "total", lineTotal);
                if (pKind == "service") subServices += lineTotal;
                else subProducts += lineTotal;
            }

            // Fill questionnaire question snapshots for answers
            var ansSpec = OrderSpec.Children[2];
            for (var i = 0; i < record.Children[2].Count; i++)
            {
                var row = record.Children[2][i];
                row.Set(ansSpec, "line", (short)(i + 1));
                var qid = (Guid)row.Get(ansSpec, "questionId")!;
                await using var qCmd = tx.CreateCommand("select question, answer_type from service_order_question where tenant_id = $1 and id = $2");
                qCmd.Parameters.AddWithValue(tx.TenantId);
                qCmd.Parameters.AddWithValue(qid);
                await using var r = await qCmd.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct))
                    throw ProblemException.Invalid($"answers[{i}].questionId", "Pergunta não encontrada.");
                row.Set(ansSpec, "question", r.GetString(0));
                row.Set(ansSpec, "answerType", r.GetString(1));
            }

            var genDiscount = record.GetDecimal("discountAmount");
            var other = record.GetDecimal("otherAmount");
            var subtotal = subProducts + subServices;
            if (genDiscount > subtotal)
                throw ProblemException.Invalid("discountAmount", "O desconto não pode ser maior que o subtotal.");

            record.Set("subtotalProducts", FinanceLedgerService.Scale2(subProducts));
            record.Set("subtotalServices", FinanceLedgerService.Scale2(subServices));
            record.Set("total", FinanceLedgerService.Scale2(subtotal - genDiscount + other));
        }

        public Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            GenericCrudEngine.RequireEditableStatus(record, EditableStatuses);
            return Task.CompletedTask;
        }
    }
}
