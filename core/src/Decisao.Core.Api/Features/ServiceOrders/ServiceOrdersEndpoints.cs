using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Purchases;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;

namespace Decisao.Core.Api.Features.ServiceOrders;

public sealed record BoardColumnResponse(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("count")] long Count,
    [property: JsonPropertyName("orders")] JsonArray Orders);

internal sealed record ServiceOrderPreload(JsonArray History, JsonArray Payments);

/// <summary>
/// Port of api/internal/serviceorders: ServiceOrder (/v1/service-orders) + ServiceOrderQuestion (/v1/service-order-questions).
/// </summary>
public static partial class ServiceOrdersEndpoints
{
    public const string ViewAllPermission = "service_orders.view_all";
    public const string OfflinePermission = "service_orders.offline";

    private static readonly string[] BoardStatuses =
        ["open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts", "completed"];

    private static readonly string[] EditableStatuses =
        ["open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts"];

    private static readonly string[] DoneStatuses =
        ["completed", "delivered", "cancelled"];

    [GeneratedRegex("^data:image/[a-zA-Z0-9.+-]+;base64,", RegexOptions.Compiled)]
    private static partial Regex DataUrlPrefixRegex();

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
            new("options", "options", ColumnKind.TextList, MaxLength: 100, DefaultValue: Array.Empty<string>(), AllowBlankElements: true),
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

    private static bool IsOverdue(DateTimeOffset? promisedAt, string? status) =>
        promisedAt.HasValue && promisedAt.Value < DateTimeOffset.UtcNow && !DoneStatuses.Contains(status ?? string.Empty, StringComparer.Ordinal);

    private static async Task<IResult> GetBoardAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.read", ct);

        var columns = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            void ApplyScope(SqlQueryBuilder qb)
            {
                qb.Push(" and o.status = any(").Bind(BoardStatuses).Push(")");
                if (!caller.Can(ViewAllPermission))
                    qb.Push(" and (o.technician_id = ").Bind(caller.UserId).Push(" or o.attendant_id = ").Bind(caller.UserId).Push(")");
                if (caller.HasStoreRestriction)
                    qb.Push(" and o.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
            }

            var countsQ = new SqlQueryBuilder("select o.status, count(*) from active_service_order o where o.tenant_id = ").BindTenant(caller, "o.");
            ApplyScope(countsQ);
            countsQ.Push(" group by o.status");

            var counts = new Dictionary<string, long>(StringComparer.Ordinal);
            await using (var cmd = countsQ.BuildCommand(conn))
            await using (var r = await cmd.ExecuteReaderAsync(token))
            {
                while (await r.ReadAsync(token))
                    counts[r.GetString(0)] = r.GetInt64(1);
            }

            var cardsQ = new SqlQueryBuilder("""
                select id, code, priority, customer_id, customer_name, technician_id, promised_at, status, total from (
                    select o.id, o.code, o.priority, o.customer_id, p.name as customer_name,
                           o.technician_id, o.promised_at, o.status, o.total, o.number,
                           row_number() over (partition by o.status order by o.promised_at is null, o.promised_at, o.number) as position
                    from active_service_order o
                    left join active_partner p on p.company_uuid = o.company_uuid and p.id = o.customer_id
                    where o.tenant_id = 
                """).BindTenant(caller, "o.");
            ApplyScope(cardsQ);
            cardsQ.Push(") ranked where position <= 50 order by promised_at is null, promised_at, number");

            var byStatus = new Dictionary<string, JsonArray>(StringComparer.Ordinal);
            foreach (var st in BoardStatuses) byStatus[st] = [];

            await using (var cmd = cardsQ.BuildCommand(conn))
            await using (var r = await cmd.ExecuteReaderAsync(token))
            {
                while (await r.ReadAsync(token))
                {
                    var st = r.GetString(7);
                    var promised = r.IsDBNull(6) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(6);
                    var card = new JsonObject
                    {
                        ["id"] = r.GetGuid(0).ToString(),
                        ["code"] = r.GetString(1),
                        ["priority"] = r.GetString(2),
                        ["customerId"] = r.GetGuid(3).ToString(),
                        ["customerName"] = r.IsDBNull(4) ? null : r.GetString(4),
                        ["technicianId"] = r.IsDBNull(5) ? null : r.GetGuid(5).ToString(),
                        ["promisedAt"] = promised?.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                        ["overdue"] = IsOverdue(promised, st),
                        ["total"] = FinanceLedgerService.Scale2(r.GetDecimal(8)).ToString("F2", CultureInfo.InvariantCulture)
                    };
                    if (byStatus.TryGetValue(st, out var arr))
                        arr.Add((JsonNode)card);
                }
            }

            return BoardStatuses.Select(st => new BoardColumnResponse(st, counts.GetValueOrDefault(st), byStatus[st])).ToArray();
        }, ct);

        return Results.Ok(columns);
    }

    private static async Task<IResult> AssignAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.assign", ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, ct);
        var techRaw = AuthParitySupport.OptionalString(body, "technicianId");
        if (string.IsNullOrWhiteSpace(techRaw) || !Guid.TryParse(techRaw, out var technicianId))
            throw ProblemException.Invalid("technicianId", "não deve ser nulo");

        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(existing.GetGuid("storeId"));
        var status = existing.GetString("status") ?? string.Empty;
        if (status is "delivered" or "cancelled")
            throw GenericCrudEngine.InvalidDocumentStatus(status, "atribuir");

        await RequireActiveMemberAsync(tx, technicianId, "technicianId", ct);

        var updated = existing.Clone();
        updated.Set("technicianId", technicianId);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return await ReturnPresentedAsync(ctx, db, caller, id, ct);
    }

    private static async Task<IResult> MoveStatusAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, ct);
        var to = AuthParitySupport.OptionalString(body, "status")?.Trim();
        var notes = AuthParitySupport.OptionalString(body, "notes");

        var errors = new ValidationErrors();
        if (string.IsNullOrWhiteSpace(to) || to is not ("diagnosing" or "awaiting_approval" or "in_progress" or "awaiting_parts" or "cancelled"))
            errors.Add("status", "status inválido");
        if (notes is not null && notes.Length > 1000)
            errors.Add("notes", "deve ter no máximo 1000 caracteres");
        errors.ThrowIfAny();

        if (to == "cancelled")
            return await CancelInternalAsync(ctx, id, string.IsNullOrWhiteSpace(notes) ? "Cancelada" : notes.Trim(), caller, db, ct);

        caller.Require("service_orders.update");
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await FindVisibleForUpdateAsync(tx, caller, id, ct);
        var from = existing.GetString("status") ?? string.Empty;
        if (!AllowedTransitions(from).Contains(to!, StringComparer.Ordinal))
            throw ProblemException.Conflict("invalid_transition", $"A OS não vai de {from} para {to}.");

        var updated = existing.Clone();
        var warehouseId = updated.GetGuid("warehouseId")!.Value;

        if (from == "completed")
        {
            caller.Require("service_orders.complete");
            await ReturnAppliedPartsAsync(tx, updated, ct);
            updated.Set("completedAt", null);
            updated.Set("warrantyUntil", null);
        }

        if (to == "in_progress")
        {
            if (updated.GetInstant("startedAt") is null)
                updated.Set("startedAt", tx.Now);
            if (!updated.GetBool("stockReserved"))
            {
                var partLines = ExtractPartLines(updated, onlyNotApplied: true);
                await StockService.ReserveAsync(tx, warehouseId, partLines, ct);
                updated.Set("stockReserved", true);
            }
        }
        else if (to == "awaiting_approval")
        {
            updated.Set("approvalStatus", "pending");
        }

        updated.Set("status", to);
        await RecordStatusHistoryAsync(tx, id, from, to!, notes, ct);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return await ReturnPresentedAsync(ctx, db, caller, id, ct);
    }

    private static async Task<IResult> ApproveAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.update", ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, ct);

        bool? approved = null;
        if (body.TryGetPropertyValue("approved", out var appNode) && appNode is JsonValue appVal && appVal.TryGetValue<bool>(out var appBool))
            approved = appBool;
        var approvedByName = AuthParitySupport.OptionalString(body, "approvedByName")?.Trim();
        var channel = (AuthParitySupport.OptionalString(body, "channel") ?? AuthParitySupport.OptionalString(body, "approvalChannel"))?.Trim();

        var errors = new ValidationErrors();
        if (approved is null)
            errors.Add("approved", "não deve ser nulo");
        if (approvedByName is not null && approvedByName.Length > 255)
            errors.Add("approvedByName", "deve ter no máximo 255 caracteres");
        if (!string.IsNullOrEmpty(channel) && channel is not ("presencial" or "whatsapp" or "telefone" or "email"))
            errors.Add("channel", "formato inválido");
        errors.ThrowIfAny();

        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await FindVisibleForUpdateAsync(tx, caller, id, ct);
        var current = existing.GetString("status") ?? string.Empty;
        if (current != "awaiting_approval")
            throw GenericCrudEngine.InvalidDocumentStatus(current, "aprovar");

        var updated = existing.Clone();
        updated.Set("approvalStatus", approved!.Value ? "approved" : "rejected");
        updated.Set("approvedAt", tx.Now);
        updated.Set("approvedByName", string.IsNullOrWhiteSpace(approvedByName) ? null : approvedByName);
        updated.Set("approvalChannel", string.IsNullOrWhiteSpace(channel) ? null : channel);

        if (approved.Value)
        {
            var by = string.IsNullOrWhiteSpace(approvedByName) ? "cliente" : approvedByName;
            updated.Set("status", "approved");
            await RecordStatusHistoryAsync(tx, id, current, "approved", $"Aprovada por {by}", ct);
        }
        else
        {
            await RecordStatusHistoryAsync(tx, id, current, current, "Orçamento recusado", ct);
        }

        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return await ReturnPresentedAsync(ctx, db, caller, id, ct);
    }

    private static async Task<IResult> CompleteAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.complete", ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, ct);

        var diagnosis = AuthParitySupport.OptionalString(body, "diagnosis");
        var solution = AuthParitySupport.OptionalString(body, "solution");
        int? warrantyDays = null;
        if (body.TryGetPropertyValue("warrantyDays", out var wdNode) && wdNode is not null)
        {
            if (wdNode is not JsonValue wdv || !wdv.TryGetValue<int>(out var wdVal))
                throw ProblemException.BadRequest("JSON inválido: o valor de 'warrantyDays' deve ser um número inteiro.");
            warrantyDays = wdVal;
        }

        var errors = new ValidationErrors();
        if (diagnosis is not null && diagnosis.Length > 5000)
            errors.Add("diagnosis", "deve ter no máximo 5000 caracteres");
        if (solution is not null && solution.Length > 5000)
            errors.Add("solution", "deve ter no máximo 5000 caracteres");
        if (warrantyDays is < 0 or > 3650)
            errors.Add("warrantyDays", "deve estar entre 0 e 3650");
        errors.ThrowIfAny();

        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await FindVisibleForUpdateAsync(tx, caller, id, ct);

        var current = existing.GetString("status") ?? string.Empty;
        var approval = existing.GetString("approvalStatus") ?? string.Empty;
        if (current != "in_progress" && !(current == "awaiting_approval" && approval == "rejected"))
            throw GenericCrudEngine.InvalidDocumentStatus(current, "concluir");

        var updated = existing.Clone();
        if (diagnosis is not null) updated.Set("diagnosis", diagnosis);
        if (solution is not null) updated.Set("solution", solution);
        if (warrantyDays.HasValue) updated.Set("warrantyDays", warrantyDays.Value);

        if (string.IsNullOrWhiteSpace(updated.GetString("diagnosis")) && string.IsNullOrWhiteSpace(updated.GetString("solution")))
            throw ProblemException.Invalid("solution", "Informe o diagnóstico ou a solução.");

        var warehouseId = updated.GetGuid("warehouseId")!.Value;
        var itemSpec = OrderSpec.Children[1];

        await StockService.CheckItemLotsAsync(tx, updated, 1, required: true, ct);

        var unappliedParts = new List<(ChildRow Row, StockLine Line)>();
        foreach (var row in updated.Children[1])
        {
            if (row.Get(itemSpec, "kind") as string == "product" && row.Get(itemSpec, "stockApplied") is not true)
            {
                unappliedParts.Add((row, new StockLine(
                    (Guid)row.Get(itemSpec, "productId")!,
                    (decimal)row.Get(itemSpec, "quantity")!,
                    Lots: StockService.ItemLots(itemSpec, row))));
            }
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
                decimal unitCost;
                if (moved[i] is not null)
                {
                    unitCost = moved[i]!.UnitCost;
                }
                else
                {
                    await using var cCmd = tx.CreateCommand("select average_cost from active_product where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2");
                    cCmd.Parameters.AddWithValue(caller.CompanyId);
                    cCmd.Parameters.AddWithValue(unappliedParts[i].Line.ProductId);
                    unitCost = await cCmd.ExecuteScalarAsync(ct) is decimal d ? d : 0m;
                }
                unappliedParts[i].Row.Set(itemSpec, "unitCost", StockService.Scale(unitCost, 4));
                unappliedParts[i].Row.Set(itemSpec, "stockApplied", true);
            }
        }

        var wd = Math.Max((int)(updated.Get("warrantyDays") ?? 90), 0);
        updated.Set("status", "completed");
        updated.Set("completedAt", tx.Now);
        updated.Set("warrantyUntil", DateOnly.FromDateTime(DateTime.UtcNow).AddDays(wd));
        await RecordStatusHistoryAsync(tx, id, current, "completed", null, ct);

        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return await ReturnPresentedAsync(ctx, db, caller, id, ct);
    }

    private static async Task<IResult> DeliverAsync(HttpContext ctx, Guid id, DbSession db, IFileStorage storage, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.complete", ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, ct);

        Guid? paymentTermId = null;
        if (body.TryGetPropertyValue("paymentTermId", out var ptNode) && ptNode is not null)
        {
            if (ptNode is not JsonValue ptv || !ptv.TryGetValue<string>(out var ptStr) || !Guid.TryParse(ptStr, out var ptGuid))
                throw ProblemException.BadRequest("JSON inválido: o valor de 'paymentTermId' deve ser um UUID.");
            paymentTermId = ptGuid;
        }

        byte[]? signatureBytes = null;
        string? signatureExt = null;
        string? signatureContentType = null;
        var rawSig = AuthParitySupport.OptionalString(body, "signature");
        if (!string.IsNullOrWhiteSpace(rawSig))
        {
            var cleaned = DataUrlPrefixRegex().Replace(rawSig.Trim(), string.Empty);
            try
            {
                signatureBytes = Convert.FromBase64String(cleaned);
                if (signatureBytes.Length == 0)
                    throw ProblemException.Invalid("signature", "A assinatura deve ser uma imagem PNG em base64.");
                (signatureExt, signatureContentType) = ImageService.DetectImageFormat(signatureBytes);
            }
            catch (FormatException)
            {
                throw ProblemException.Invalid("signature", "A assinatura deve ser uma imagem PNG em base64.");
            }
            catch (ProblemException ex) when (ex.Status == 415)
            {
                throw ProblemException.Invalid("signature", "A assinatura deve ser uma imagem PNG em base64.");
            }
        }

        var payments = ParseDeliverPayments(body);

        string? uploadedSigKey = null;
        if (signatureBytes is not null)
        {
            uploadedSigKey = $"{caller.CompanyId}/service-orders/{id}/signature-{Guid.CreateVersion7()}{signatureExt}";
            await storage.PutAsync(uploadedSigKey, signatureBytes, signatureContentType!, "private, max-age=31536000", ct);
        }

        string? previousSigKey = null;
        try
        {
            await using var tx = await db.BeginWriteAsync(caller, ct);
            var existing = await FindVisibleForUpdateAsync(tx, caller, id, ct);
            var current = existing.GetString("status") ?? string.Empty;
            if (current != "completed")
                throw GenericCrudEngine.InvalidDocumentStatus(current, "entregar");

            var updated = existing.Clone();
            var total = updated.GetDecimal("total");
            var code = updated.GetString("code") ?? id.ToString();
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var categoryCode = updated.GetDecimal("subtotalServices") >= updated.GetDecimal("subtotalProducts") ? "1.02" : "1.01";
            var categoryId = await FinanceLedgerService.FindSystemCategoryAsync(tx, categoryCode, ct);
            var feeCategoryId = await FinanceLedgerService.FindSystemCategoryAsync(tx, "2.11", ct);
            var effectiveTerm = paymentTermId ?? updated.GetGuid("paymentTermId");

            if (payments.Count == 0 && total > 0m)
            {
                if (!effectiveTerm.HasValue || !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, caller.CompanyId, RegistersEndpoints.PaymentTermSpec, effectiveTerm.Value, ct))
                    throw ProblemException.Invalid("payments", "Informe os pagamentos ou a condição de pagamento.");

                if (categoryId.HasValue)
                {
                    var insts = await FinanceLedgerService.BuildInstallmentsFromTermAsync(tx, effectiveTerm.Value, today, total, ct);
                    await FinanceLedgerService.CreateTitleAsync(tx, new TitleCreateRequest(
                        Kind: "receivable",
                        PartnerId: updated.GetGuid("customerId"),
                        Description: $"OS {code}",
                        CategoryId: categoryId.Value,
                        StoreId: updated.GetGuid("storeId"),
                        IssueDate: today,
                        TotalAmount: total,
                        SourceType: "service_order",
                        SourceId: id,
                        DocumentNumber: code,
                        Installments: insts), ct);
                }
            }
            else if (payments.Count > 0)
            {
                var sum = FinanceLedgerService.Scale2(payments.Sum(p => p.Amount));
                if (sum != total)
                    throw ProblemException.Invalid("payments", $"A soma dos pagamentos ({sum:F2}) deve ser igual ao total ({total:F2}).");

                Guid? activeCashSessionId = null;
                Guid? activeCashAccountId = null;
                await using (var csCmd = tx.CreateCommand("""
                    select id, financial_account_id
                    from cash_session
                    where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and store_id = $2 and operator_id = $3 and status = 'open'
                    order by opened_at desc limit 1
                    """))
                {
                    csCmd.Parameters.AddWithValue(caller.CompanyId);
                    csCmd.Parameters.AddWithValue(updated.GetGuid("storeId")!.Value);
                    csCmd.Parameters.AddWithValue(caller.UserId);
                    await using var r = await csCmd.ExecuteReaderAsync(ct);
                    if (await r.ReadAsync(ct))
                    {
                        activeCashSessionId = r.GetGuid(0);
                        activeCashAccountId = r.GetGuid(1);
                    }
                }

                for (var i = 0; i < payments.Count; i++)
                {
                    var p = payments[i];
                    string pmName, pmKind;
                    Guid? pmAccountId;
                    decimal feePct;
                    int daysToSettle;
                    short maxInst;
                    bool generatesReceivable, allowsChange, active;

                    await using (var pmCmd = tx.CreateCommand("""
                        select name, kind, financial_account_id, fee_percent, days_to_settle, max_installments,
                               generates_receivable, allows_change, active
                        from active_payment_method where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2
                        """))
                    {
                        pmCmd.Parameters.AddWithValue(caller.CompanyId);
                        pmCmd.Parameters.AddWithValue(p.PaymentMethodId);
                        await using var r = await pmCmd.ExecuteReaderAsync(ct);
                        if (!await r.ReadAsync(ct))
                            throw ProblemException.Invalid($"payments[{i}].paymentMethodId", "Forma de pagamento não encontrada ou inativa.");
                        pmName = r.GetString(0);
                        pmKind = r.GetString(1);
                        pmAccountId = r.IsDBNull(2) ? null : r.GetGuid(2);
                        feePct = r.GetDecimal(3);
                        daysToSettle = r.GetInt32(4);
                        maxInst = r.GetInt16(5);
                        generatesReceivable = r.GetBoolean(6);
                        allowsChange = r.GetBoolean(7);
                        active = r.GetBoolean(8);
                    }

                    if (!active)
                        throw ProblemException.Invalid($"payments[{i}].paymentMethodId", "Forma de pagamento não encontrada ou inativa.");
                    if (p.Installments > maxInst)
                        throw ProblemException.Invalid($"payments[{i}].installments", $"{pmName} aceita até {maxInst} parcelas.");
                    if (p.ReceivedAmount.HasValue)
                    {
                        if (!allowsChange)
                            throw ProblemException.Invalid($"payments[{i}].receivedAmount", $"{pmName} não dá troco.");
                        if (p.ReceivedAmount.Value < p.Amount)
                            throw ProblemException.Invalid($"payments[{i}].receivedAmount", "O valor recebido é menor que o pagamento.");
                    }

                    // Persist service_order_payment row
                    await using (var ins = tx.CreateCommand("""
                        insert into service_order_payment (
                            company_uuid, id, service_order_id, created_at, created_by,
                            payment_method_id, amount, installments, received_amount,
                            authorization_code, card_brand, pix_txid, first_due_date, notes)
                        values (public.core_company($1), $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14)
                        """))
                    {
                        ins.Parameters.AddWithValue(caller.CompanyId);
                        ins.Parameters.AddWithValue(Guid.CreateVersion7());
                        ins.Parameters.AddWithValue(id);
                        ins.Parameters.AddWithValue(tx.Now);
                        ins.Parameters.AddWithValue(caller.UserId);
                        ins.Parameters.AddWithValue(p.PaymentMethodId);
                        ins.Parameters.AddWithValue(p.Amount);
                        ins.Parameters.AddWithValue(p.Installments);
                        ins.Parameters.AddWithValue((object?)p.ReceivedAmount ?? DBNull.Value);
                        ins.Parameters.AddWithValue((object?)p.AuthorizationCode ?? DBNull.Value);
                        ins.Parameters.AddWithValue((object?)p.CardBrand ?? DBNull.Value);
                        ins.Parameters.AddWithValue((object?)p.PixTxid ?? DBNull.Value);
                        ins.Parameters.AddWithValue((object?)p.FirstDueDate ?? DBNull.Value);
                        ins.Parameters.AddWithValue((object?)p.Notes ?? DBNull.Value);
                        await ins.ExecuteNonQueryAsync(ct);
                    }

                    if (!categoryId.HasValue) continue;
                    var desc = $"OS {code} ({pmName})";

                    if (generatesReceivable)
                    {
                        var insts = FinanceLedgerService.SplitEqualInstallments(p.FirstDueDate ?? today.AddDays(30), p.Installments, p.Amount, p.PaymentMethodId);
                        await FinanceLedgerService.CreateTitleAsync(tx, new TitleCreateRequest(
                            Kind: "receivable",
                            PartnerId: updated.GetGuid("customerId"),
                            Description: desc,
                            CategoryId: categoryId.Value,
                            StoreId: updated.GetGuid("storeId"),
                            IssueDate: today,
                            TotalAmount: p.Amount,
                            SourceType: "service_order",
                            SourceId: id,
                            DocumentNumber: code,
                            Installments: insts), ct);
                    }
                    else
                    {
                        var accountId = pmKind == "cash" && activeCashAccountId.HasValue
                            ? activeCashAccountId.Value
                            : pmAccountId ?? throw ProblemException.Invalid($"payments[{i}].paymentMethodId", $"{pmName} não tem conta financeira: informe-a na forma de pagamento.");

                        var due = today.AddDays(Math.Max(daysToSettle, 0));
                        var titleId = await FinanceLedgerService.CreateTitleAsync(tx, new TitleCreateRequest(
                            Kind: "receivable",
                            PartnerId: updated.GetGuid("customerId"),
                            Description: desc,
                            CategoryId: categoryId.Value,
                            StoreId: updated.GetGuid("storeId"),
                            IssueDate: today,
                            TotalAmount: p.Amount,
                            SourceType: "service_order",
                            SourceId: id,
                            DocumentNumber: code,
                            Installments: [(due, p.Amount, p.PaymentMethodId)]), ct);

                        Guid? instId;
                        await using (var iCmd = tx.CreateCommand("select id from active_financial_installment where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and title_id = $2 limit 1"))
                        {
                            iCmd.Parameters.AddWithValue(caller.CompanyId);
                            iCmd.Parameters.AddWithValue(titleId);
                            instId = await iCmd.ExecuteScalarAsync(ct) as Guid?;
                        }

                        var feeAmt = feePct > 0m ? FinanceLedgerService.Scale2(p.Amount * (feePct / 100m)) : 0m;
                        if (instId.HasValue)
                        {
                            await using var updInst = tx.CreateCommand("""
                                update active_financial_installment
                                set status = 'paid', paid_amount = amount, paid_at = $1, fee_amount = $2, updated_at = $3, updated_by = $4
                                where tenant_id = public.core_tenant($5) and company_uuid = public.core_company($5) and id = $6
                                """);
                            updInst.Parameters.AddWithValue(today);
                            updInst.Parameters.AddWithValue(feeAmt);
                            updInst.Parameters.AddWithValue(tx.Now);
                            updInst.Parameters.AddWithValue(caller.UserId);
                            updInst.Parameters.AddWithValue(caller.CompanyId);
                            updInst.Parameters.AddWithValue(instId.Value);
                            await updInst.ExecuteNonQueryAsync(ct);

                            await using var updTitle = tx.CreateCommand("""
                                update active_financial_title
                                set status = 'paid', paid_amount = total_amount, updated_at = $1, updated_by = $2
                                where tenant_id = public.core_tenant($3) and company_uuid = public.core_company($3) and id = $4
                                """);
                            updTitle.Parameters.AddWithValue(tx.Now);
                            updTitle.Parameters.AddWithValue(caller.UserId);
                            updTitle.Parameters.AddWithValue(caller.CompanyId);
                            updTitle.Parameters.AddWithValue(titleId);
                            await updTitle.ExecuteNonQueryAsync(ct);
                        }

                        await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                            AccountId: accountId,
                            Direction: FinanceLedgerService.Credit,
                            Amount: p.Amount,
                            Kind: "settlement",
                            Description: desc,
                            TransactionDate: today,
                            CategoryId: categoryId,
                            PartnerId: updated.GetGuid("customerId"),
                            InstallmentId: instId,
                            CashSessionId: pmKind == "cash" ? activeCashSessionId : null,
                            PrincipalAmount: p.Amount), ct);

                        if (feeAmt > 0m)
                        {
                            await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                                AccountId: accountId,
                                Direction: FinanceLedgerService.Debit,
                                Amount: feeAmt,
                                Kind: "fee",
                                Description: $"Taxa {pmName} — OS {code}",
                                TransactionDate: today,
                                CategoryId: feeCategoryId,
                                PartnerId: updated.GetGuid("customerId"),
                                InstallmentId: instId), ct);
                        }
                    }
                }
            }

            if (uploadedSigKey is not null)
            {
                previousSigKey = existing.GetString("customerSignaturePath");
                updated.Set("customerSignaturePath", uploadedSigKey);
            }

            updated.Set("paidAmount", FinanceLedgerService.Scale2(total));
            updated.Set("status", "delivered");
            updated.Set("deliveredAt", tx.Now);
            await RecordStatusHistoryAsync(tx, id, current, "delivered", null, ct);
            await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
            await tx.CommitAsync(ct);
        }
        catch
        {
            if (uploadedSigKey is not null)
            {
                try { await storage.DeleteAsync(uploadedSigKey, CancellationToken.None); } catch { }
            }
            throw;
        }

        if (!string.IsNullOrWhiteSpace(previousSigKey))
        {
            try { await storage.DeleteAsync(previousSigKey, CancellationToken.None); } catch { }
        }

        return await ReturnPresentedAsync(ctx, db, caller, id, ct);
    }

    private static async Task<IResult> CancelAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, ct);
        var reason = AuthParitySupport.OptionalString(body, "reason")?.Trim();
        if (string.IsNullOrWhiteSpace(reason))
            throw ProblemException.Invalid("reason", "não deve estar em branco");
        if (reason.Length > 1000)
            throw ProblemException.Invalid("reason", "deve ter no máximo 1000 caracteres");

        return await CancelInternalAsync(ctx, id, reason, caller, db, ct);
    }

    private static async Task<IResult> CancelInternalAsync(HttpContext ctx, Guid id, string reason, CallerContext caller, DbSession db, CancellationToken ct)
    {
        caller.Require("service_orders.cancel");
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await FindVisibleForUpdateAsync(tx, caller, id, ct);
        var current = existing.GetString("status") ?? string.Empty;
        if (current is "delivered" or "cancelled")
            throw GenericCrudEngine.InvalidDocumentStatus(current, "cancelar");

        var updated = existing.Clone();
        var warehouseId = updated.GetGuid("warehouseId")!.Value;

        if (updated.GetBool("stockReserved"))
        {
            await StockService.ReleaseAsync(tx, warehouseId, ExtractPartLines(updated, onlyNotApplied: true), ct);
            updated.Set("stockReserved", false);
        }

        await ReturnAppliedPartsAsync(tx, updated, ct);

        updated.Set("status", "cancelled");
        updated.Set("cancelledAt", tx.Now);
        updated.Set("cancelReason", reason);
        await RecordStatusHistoryAsync(tx, id, current, "cancelled", reason, ct);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return await ReturnPresentedAsync(ctx, db, caller, id, ct);
    }

    private static async Task<CrudRecord> FindVisibleForUpdateAsync(DbWriteTx tx, CallerContext caller, Guid id, CancellationToken ct)
    {
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, true, ct)
            ?? throw ProblemException.NotFound();
        caller.RequireStoreAccess(existing.GetGuid("storeId"));
        if (!OrderSpec.Hooks.CanSee(caller, existing))
            throw ProblemException.NotFound();
        return existing;
    }

    internal static async Task<IResult> ReturnPresentedAsync(HttpContext ctx, DbSession db, CallerContext caller, Guid id, CancellationToken ct)
    {
        var saved = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var found = await GenericCrudEngine.FindRecordAsync(conn, null, caller.CompanyId, OrderSpec, id, false, token)
                ?? throw ProblemException.NotFound();
            await OrderSpec.Hooks.PreloadAsync(conn, null, caller, [found], token);
            return found;
        }, ct);

        return GenericCrudEngine.WriteRecordResult(caller, saved, ctx.RequestServices);
    }

    private static async Task RequireActiveMemberAsync(DbWriteTx tx, Guid userId, string field, CancellationToken ct)
    {
        await using var cmd = tx.CreateCommand("select exists (select 1 from membership where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and user_id = $2 and status = 'active')");
        cmd.Parameters.AddWithValue(tx.TenantId);
        cmd.Parameters.AddWithValue(userId);
        if ((bool)(await cmd.ExecuteScalarAsync(ct))! is false)
            throw ProblemException.Invalid(field, "O usuário não é um membro ativo da empresa.");
    }

    private static async Task RecordStatusHistoryAsync(DbWriteTx tx, Guid orderId, string? fromStatus, string toStatus, string? notes, CancellationToken ct)
    {
        var cleanNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        await using var cmd = tx.CreateCommand("""
            insert into service_order_status_history (
                company_uuid, id, created_at, created_by, service_order_id, from_status, to_status, notes, changed_at)
            values (public.core_company($1), $2, $3, $4, $5, $6, $7, $8, $3)
            """);
        cmd.Parameters.AddWithValue(tx.TenantId);
        cmd.Parameters.AddWithValue(Guid.CreateVersion7());
        cmd.Parameters.AddWithValue(tx.Now);
        cmd.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
        cmd.Parameters.AddWithValue(orderId);
        cmd.Parameters.AddWithValue((object?)fromStatus ?? DBNull.Value);
        cmd.Parameters.AddWithValue(toStatus);
        cmd.Parameters.AddWithValue((object?)cleanNotes ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static StockLine[] ExtractPartLines(CrudRecord order, bool onlyNotApplied)
    {
        var itemSpec = OrderSpec.Children[1];
        return order.Children[1]
            .Where(r => r.Get(itemSpec, "kind") as string == "product" && (!onlyNotApplied || r.Get(itemSpec, "stockApplied") is not true))
            .Select(r => new StockLine(
                (Guid)r.Get(itemSpec, "productId")!,
                (decimal)r.Get(itemSpec, "quantity")!,
                Lots: StockService.ItemLots(itemSpec, r)))
            .ToArray();
    }

    private static async Task ReturnAppliedPartsAsync(DbWriteTx tx, CrudRecord order, CancellationToken ct)
    {
        var warehouseId = order.GetGuid("warehouseId")!.Value;
        var itemSpec = OrderSpec.Children[1];
        var appliedRows = order.Children[1]
            .Where(r => r.Get(itemSpec, "kind") as string == "product" && r.Get(itemSpec, "stockApplied") is true)
            .ToList();

        if (appliedRows.Count == 0) return;

        var returnLines = appliedRows.Select(r => new StockLine(
            (Guid)r.Get(itemSpec, "productId")!,
            (decimal)r.Get(itemSpec, "quantity")!,
            (decimal?)r.Get(itemSpec, "unitCost"),
            Lots: StockService.ItemLots(itemSpec, r))).ToArray();

        await StockService.MoveLinesAsync(
            tx, warehouseId, StockService.DirectionIn,
            new StockMoveSource("service_order_return", "service_order", order.Id, LotsOptional: true),
            returnLines, allowNegative: false, ct);

        foreach (var r in appliedRows)
            r.Set(itemSpec, "stockApplied", false);
    }

    private sealed record ParsedDeliverPayment(
        Guid PaymentMethodId,
        decimal Amount,
        short Installments,
        decimal? ReceivedAmount,
        string? AuthorizationCode,
        string? CardBrand,
        string? PixTxid,
        DateOnly? FirstDueDate,
        string? Notes);

    private static List<ParsedDeliverPayment> ParseDeliverPayments(JsonObject body)
    {
        var list = new List<ParsedDeliverPayment>();
        if (!body.TryGetPropertyValue("payments", out var node) || node is null)
            return list;
        if (node is not JsonArray arr)
            throw ProblemException.BadRequest("JSON inválido: 'payments' deve ser uma lista.");

        var errors = new ValidationErrors();
        for (var i = 0; i < arr.Count; i++)
        {
            if (arr[i] is not JsonObject obj)
                throw ProblemException.BadRequest($"JSON inválido: item {i} de 'payments' deve ser um objeto.");

            var pmStr = AuthParitySupport.OptionalString(obj, "paymentMethodId");
            Guid pmId = Guid.Empty;
            if (string.IsNullOrWhiteSpace(pmStr) || !Guid.TryParse(pmStr, out pmId))
                errors.Add($"payments[{i}].paymentMethodId", "não deve ser nulo");

            decimal amt = 0m;
            if (!TryReadDecimal(obj, "amount", out amt) || amt < 0.01m)
                errors.Add($"payments[{i}].amount", "deve ser maior que zero");

            short inst = 1;
            if (obj.TryGetPropertyValue("installments", out var instNode) && instNode is not null)
            {
                if (instNode is not JsonValue iv || !iv.TryGetValue<short>(out inst))
                    throw ProblemException.BadRequest($"JSON inválido: 'payments[{i}].installments' deve ser um inteiro.");
                if (inst < 1 || inst > 48)
                    errors.Add($"payments[{i}].installments", "deve estar entre 1 e 48");
            }

            decimal? received = null;
            if (obj.TryGetPropertyValue("receivedAmount", out var recNode) && recNode is not null)
            {
                if (!TryReadDecimal(obj, "receivedAmount", out var recVal) || recVal < 0m)
                    errors.Add($"payments[{i}].receivedAmount", "deve ser maior ou igual a 0");
                else
                    received = FinanceLedgerService.Scale2(recVal);
            }

            DateOnly? firstDue = null;
            var dueStr = AuthParitySupport.OptionalString(obj, "firstDueDate");
            if (!string.IsNullOrWhiteSpace(dueStr))
            {
                if (!DateOnly.TryParseExact(dueStr.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                    throw ProblemException.BadRequest($"JSON inválido: 'payments[{i}].firstDueDate' deve ser uma data.");
                firstDue = d;
            }

            list.Add(new ParsedDeliverPayment(
                pmId,
                FinanceLedgerService.Scale2(amt),
                inst,
                received,
                AuthParitySupport.OptionalString(obj, "authorizationCode"),
                AuthParitySupport.OptionalString(obj, "cardBrand"),
                AuthParitySupport.OptionalString(obj, "pixTxid"),
                firstDue,
                AuthParitySupport.OptionalString(obj, "notes")));
        }

        errors.ThrowIfAny();
        return list;
    }

    private static bool TryReadDecimal(JsonObject obj, string prop, out decimal value)
    {
        value = 0m;
        if (!obj.TryGetPropertyValue(prop, out var node) || node is not JsonValue jv)
            return false;
        if (jv.TryGetValue<decimal>(out value)) return true;
        if (jv.TryGetValue<string>(out var s) && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out value))
            return true;
        return false;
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
        private sealed record QuestionRow(Guid Id, string Text, string Kind, string[] Options, bool Required, bool Active);

        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            if (existing is not null)
            {
                GenericCrudEngine.RequireEditableStatus(existing, EditableStatuses);
                record.Set("attendantId", existing.GetGuid("attendantId"));
                record.Set("technicianId", existing.GetGuid("technicianId"));
                record.Set("offlineAt", existing.GetInstant("offlineAt"));
            }
            else if (record.Get("number") is null)
            {
                var (num, code) = await tx.NextDocumentNumberAsync("service_order", ct);
                record.Set("number", num);
                record.Set("code", code);
                record.Set("status", "open");
                if (record.GetGuid("attendantId") is null || !caller.Can(ViewAllPermission))
                    record.Set("attendantId", caller.UserId);
                if (record.GetGuid("technicianId") is not null)
                    caller.Require("service_orders.assign");

                record.Set("openedAt", tx.Now);
                if (!record.ProvidedFields.Contains("warrantyDays"))
                {
                    var defWarranty = await LoadDefaultWarrantyDaysAsync(tx, ct);
                    record.Set("warrantyDays", defWarranty);
                }

                if (record.GetInstant("offlineAt") is { } offAt)
                {
                    caller.Require(OfflinePermission);
                    if (offAt > tx.Now)
                    {
                        offAt = tx.Now;
                        record.Set("offlineAt", offAt);
                    }
                    record.Set("openedAt", offAt);
                }

                record.Set("stockReserved", false);
            }

            string? customerName = null;
            var customerActive = false;
            var customerId = record.GetGuid("customerId");
            if (customerId.HasValue)
            {
                await using var cCmd = tx.CreateCommand("select name, active from active_partner where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2");
                cCmd.Parameters.AddWithValue(tx.TenantId);
                cCmd.Parameters.AddWithValue(customerId.Value);
                await using var r = await cCmd.ExecuteReaderAsync(ct);
                if (await r.ReadAsync(ct))
                {
                    customerName = r.GetString(0);
                    customerActive = r.GetBoolean(1);
                }
            }
            if (!customerActive)
                throw ProblemException.Invalid("customerId", "Cliente não encontrado.");

            if (string.IsNullOrWhiteSpace(record.GetString("contactName")))
                record.Set("contactName", customerName);

            var storeId = record.GetGuid("storeId")!.Value;
            if (!await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.StoreSpec, storeId, ct))
                throw ProblemException.Invalid("storeId", "Loja não encontrada.");

            var whId = record.GetGuid("warehouseId");
            if (whId is null)
            {
                await using var defCmd = tx.CreateCommand("select id from active_warehouse where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and store_id = $2 and is_default order by id limit 1");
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

            if (record.GetGuid("technicianId") is { } techId)
                await RequireActiveMemberAsync(tx, techId, "technicianId", ct);

            if (record.GetGuid("paymentTermId") is { } ptId &&
                !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.PaymentTermSpec, ptId, ct))
                throw ProblemException.Invalid("paymentTermId", "Condição de pagamento não encontrada.");

            await CheckAnswersAsync(tx, record, existing, ct);

            await StockService.CheckItemLotsAsync(tx, record, 1, required: false, ct);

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
                bool active;
                string? svcCode;

                await using (var pCmd = tx.CreateCommand("select name, kind, sale_price, active, service_code from active_product where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2"))
                {
                    pCmd.Parameters.AddWithValue(tx.TenantId);
                    pCmd.Parameters.AddWithValue(pid);
                    await using var r = await pCmd.ExecuteReaderAsync(ct);
                    if (!await r.ReadAsync(ct))
                        throw ProblemException.Invalid($"items[{i}].productId", "Produto não encontrado ou inativo.");
                    pName = r.GetString(0);
                    pKind = r.GetString(1);
                    salePrice = r.GetDecimal(2);
                    active = r.GetBoolean(3);
                    svcCode = r.IsDBNull(4) ? null : r.GetString(4);
                }

                if (!active)
                    throw ProblemException.Invalid($"items[{i}].productId", "Produto não encontrado ou inativo.");

                if (row.Get(itemSpec, "technicianId") is Guid itemTechId)
                    await RequireActiveMemberAsync(tx, itemTechId, $"items[{i}].technicianId", ct);

                var effKind = pKind == "service" ? "service" : "product";
                row.Set(itemSpec, "kind", effKind);
                row.Set(itemSpec, "serviceCode", effKind == "service" && !string.IsNullOrWhiteSpace(svcCode) ? svcCode : null);
                if (string.IsNullOrWhiteSpace(row.Get(itemSpec, "description") as string))
                    row.Set(itemSpec, "description", pName);

                var qty = (decimal)row.Get(itemSpec, "quantity")!;
                var price = row.Get(itemSpec, "unitPrice") as decimal? ?? salePrice;
                row.Set(itemSpec, "unitPrice", FinanceLedgerService.Scale2(price));

                var gross = FinanceLedgerService.Scale2(qty * price);
                var disc = FinanceLedgerService.Scale2((decimal)(row.Get(itemSpec, "discountAmount") ?? 0m));
                row.Set(itemSpec, "discountAmount", disc);
                if (disc > gross)
                    throw ProblemException.Invalid($"items[{i}].discountAmount", "O desconto não pode ser maior que o valor do item.");

                var lineTotal = FinanceLedgerService.Scale2(gross - disc);
                row.Set(itemSpec, "total", lineTotal);
                row.Set(itemSpec, "unitCost", 0m);
                row.Set(itemSpec, "stockApplied", false);

                if (effKind == "service") subServices += lineTotal;
                else subProducts += lineTotal;
            }

            var genDiscount = record.GetDecimal("discountAmount");
            var other = record.GetDecimal("otherAmount");
            var subtotal = subProducts + subServices;
            if (genDiscount > subtotal)
                throw ProblemException.Invalid("discountAmount", "O desconto não pode ser maior que os itens.");

            record.Set("subtotalProducts", FinanceLedgerService.Scale2(subProducts));
            record.Set("subtotalServices", FinanceLedgerService.Scale2(subServices));
            record.Set("total", FinanceLedgerService.Scale2(subtotal - genDiscount + other));

            if (existing is not null && existing.GetBool("stockReserved"))
            {
                var oldWh = existing.GetGuid("warehouseId")!.Value;
                var newWh = record.GetGuid("warehouseId")!.Value;
                var oldParts = ExtractPartLines(existing, onlyNotApplied: true);
                var newParts = ExtractPartLines(record, onlyNotApplied: true);
                if (oldParts.Length > 0) await StockService.ReleaseAsync(tx, oldWh, oldParts, ct);
                if (newParts.Length > 0) await StockService.ReserveAsync(tx, newWh, newParts, ct);
            }
        }

        private static async Task<int> LoadDefaultWarrantyDaysAsync(DbWriteTx tx, CancellationToken ct)
        {
            await using var cmd = tx.CreateCommand("select settings::text from public.company where id = $1");
            cmd.Parameters.AddWithValue(tx.TenantId);
            if (await cmd.ExecuteScalarAsync(ct) is string raw && JsonNode.Parse(raw) is JsonObject obj &&
                obj.TryGetPropertyValue("defaultWarrantyDays", out var n) && n is JsonValue jv && jv.TryGetValue<int>(out var days))
            {
                return days;
            }
            return 90;
        }

        private static async Task CheckAnswersAsync(DbWriteTx tx, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            var ansSpec = OrderSpec.Children[2];
            if (existing is not null && !record.ProvidedFields.Contains("answers"))
            {
                record.Children[2].Clear();
                foreach (var r in existing.Children[2])
                {
                    var copy = new ChildRow(r.Values.Length) { Id = r.Id };
                    Array.Copy(r.Values, copy.Values, r.Values.Length);
                    record.Children[2].Add(copy);
                }
            }

            var had = new Dictionary<Guid, ChildRow>();
            if (existing is not null)
            {
                foreach (var r in existing.Children[2])
                {
                    if (r.Get(ansSpec, "questionId") is Guid qid)
                        had[qid] = r;
                }
            }

            var all = new List<QuestionRow>();
            await using (var qCmd = tx.CreateCommand("""
                select id, question, answer_type, options, required, active
                from active_service_order_question
                where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1)
                order by position, id
                """))
            {
                qCmd.Parameters.AddWithValue(tx.TenantId);
                await using var r = await qCmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    all.Add(new QuestionRow(
                        r.GetGuid(0),
                        r.GetString(1),
                        r.GetString(2),
                        r.IsDBNull(3) ? [] : r.GetFieldValue<string[]>(3),
                        r.GetBoolean(4),
                        r.GetBoolean(5)));
                }
            }

            var byId = all.ToDictionary(q => q.Id);
            var posById = new Dictionary<Guid, int>(all.Count);
            for (var i = 0; i < all.Count; i++) posById[all[i].Id] = i;

            var kept = new List<ChildRow>();
            var seen = new HashSet<Guid>();
            for (var i = 0; i < record.Children[2].Count; i++)
            {
                var row = record.Children[2][i];
                var qid = row.Get(ansSpec, "questionId") as Guid?;
                if (qid is null)
                    throw ProblemException.Invalid($"answers[{i}].questionId", "não deve ser nulo");

                var found = byId.TryGetValue(qid.Value, out var q);
                var answeredBefore = had.TryGetValue(qid.Value, out var stored);
                if (!found || (!q!.Active && !answeredBefore))
                    throw ProblemException.Invalid($"answers[{i}].questionId", "Pergunta não encontrada ou inativa.");
                if (!seen.Add(qid.Value))
                    throw ProblemException.Invalid($"answers[{i}].questionId", "A pergunta foi respondida duas vezes.");

                var given = ((row.Get(ansSpec, "answer") as string) ?? string.Empty).Trim();
                if (given.Length == 0)
                    continue;

                if (answeredBefore && given == ((stored!.Get(ansSpec, "answer") as string) ?? string.Empty))
                {
                    row.Set(ansSpec, "answer", stored.Get(ansSpec, "answer"));
                    row.Set(ansSpec, "question", stored.Get(ansSpec, "question"));
                    row.Set(ansSpec, "answerType", stored.Get(ansSpec, "answerType"));
                    kept.Add(row);
                    continue;
                }

                if (!TryNormalizeAnswer(q, given, out var normalized))
                {
                    var msg = q.Kind == "choice"
                        ? "Escolha uma das opções: " + string.Join(", ", q.Options) + "."
                        : "Responda Sim ou Não.";
                    throw ProblemException.Invalid($"answers[{i}].answer", msg);
                }

                row.Set(ansSpec, "answer", normalized);
                row.Set(ansSpec, "question", q.Text);
                row.Set(ansSpec, "answerType", q.Kind);
                kept.Add(row);
            }

            kept = kept.OrderBy(r => posById[(Guid)r.Get(ansSpec, "questionId")!]).ToList();
            for (var i = 0; i < kept.Count; i++)
                kept[i].Set(ansSpec, "line", (short)(i + 1));

            record.Children[2].Clear();
            record.Children[2].AddRange(kept);

            if (existing is null && record.GetInstant("offlineAt") is null)
            {
                var answeredSet = kept.Select(r => (Guid)r.Get(ansSpec, "questionId")!).ToHashSet();
                foreach (var q in all)
                {
                    if (q.Active && q.Required && !answeredSet.Contains(q.Id))
                        throw ProblemException.Invalid("answers", $"Responda a pergunta obrigatória \"{q.Text}\".");
                }
            }
        }

        private static bool TryNormalizeAnswer(QuestionRow q, string given, out string normalized)
        {
            if (q.Kind == "yes_no")
            {
                switch (given.ToLowerInvariant())
                {
                    case "sim":
                    case "s":
                    case "yes":
                    case "y":
                    case "true":
                        normalized = "Sim";
                        return true;
                    case "não":
                    case "nao":
                    case "n":
                    case "no":
                    case "false":
                        normalized = "Não";
                        return true;
                    default:
                        normalized = string.Empty;
                        return false;
                }
            }

            if (q.Kind == "choice")
            {
                foreach (var opt in q.Options)
                {
                    if (opt.Equals(given, StringComparison.OrdinalIgnoreCase))
                    {
                        normalized = opt;
                        return true;
                    }
                }
                normalized = string.Empty;
                return false;
            }

            normalized = given;
            return true;
        }

        public async Task AfterCreateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            await RecordStatusHistoryAsync(tx, record.Id!.Value, null, "open", null, ct);
        }

        public Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            if (record.GetString("status") != "open")
                throw ProblemException.Conflict("invalid_status", "Só uma OS aberta é excluída; cancele as demais.");
            return Task.CompletedTask;
        }

        public void Scope(CallerContext caller, SqlQueryBuilder where)
        {
            if (!caller.Can(ViewAllPermission))
                where.Push(" and (technician_id = ").Bind(caller.UserId).Push(" or attendant_id = ").Bind(caller.UserId).Push(")");
        }

        public bool CanSee(CallerContext caller, CrudRecord record) =>
            caller.Can(ViewAllPermission) ||
            record.GetGuid("technicianId") == caller.UserId ||
            record.GetGuid("attendantId") == caller.UserId;

        public bool ShouldMaskChildField(CallerContext caller, CrudRecord record, ChildSpec child, FieldSpec field)
        {
            if (child.JsonName == "equipments" && field.JsonName == "passwordHint")
                return !caller.Can(ViewAllPermission) && record.GetGuid("technicianId") != caller.UserId;
            if (child.JsonName == "items" && field.JsonName == "unitCost")
                return !caller.Can(ProductsEndpoints.ViewCostPermission);
            return false;
        }

        public void Filter(IQueryCollection query, SqlQueryBuilder where, string tenantId)
        {
            foreach (var (param, col, addDays) in new[]
            {
                ("openedFrom", "opened_at >= ", 0),
                ("openedTo", "opened_at < ", 1),
                ("promisedFrom", "promised_at >= ", 0),
                ("promisedTo", "promised_at < ", 1)
            })
            {
                var raw = query[param].FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    if (!DateOnly.TryParseExact(raw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                        throw ProblemException.BadRequest($"Valor inválido no filtro '{param}'.");
                    var instant = new DateTimeOffset(d.AddDays(addDays).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();
                    where.Push(" and " + col).Bind(instant);
                }
            }

            if (string.Equals(query["overdue"].FirstOrDefault(), "true", StringComparison.OrdinalIgnoreCase))
            {
                where.Push(" and promised_at < ").Bind(DateTimeOffset.UtcNow)
                     .Push(" and status not in ('completed', 'delivered', 'cancelled')");
            }

            var qText = query["q"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(qText))
            {
                var escaped = qText.Trim().Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
                var pattern = $"%{escaped}%";
                where.Push(" and (")
                     .Push("public.search_text(code::text) like public.search_text(").Bind(pattern).Push(")")
                     .Push(" or public.search_text(contact_name::text) like public.search_text(").Bind(pattern).Push(")")
                     .Push(" or public.search_text(reported_issue::text) like public.search_text(").Bind(pattern).Push(")")
                     .Push(" or customer_id in (select id from active_partner where company_uuid = service_order.company_uuid and public.search_text(name::text) like public.search_text(").Bind(pattern).Push("))")
                     .Push(" or exists (select 1 from active_service_order_equipment e where e.company_uuid = service_order.company_uuid and e.service_order_id = service_order.id and (")
                     .Push("public.search_text(e.serial_number::text) like public.search_text(").Bind(pattern).Push(")")
                     .Push(" or public.search_text(e.imei::text) like public.search_text(").Bind(pattern).Push(")")
                     .Push(" or public.search_text(e.model::text) like public.search_text(").Bind(pattern).Push(")")
                     .Push(" or public.search_text(e.equipment_type::text) like public.search_text(").Bind(pattern).Push(")))")
                     .Push(")");
            }
        }

        public async Task PreloadAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, CallerContext caller, List<CrudRecord> records, CancellationToken ct)
        {
            if (records.Count == 0) return;
            var ids = records.Where(r => r.Id.HasValue).Select(r => r.Id!.Value).ToArray();
            if (ids.Length == 0) return;

            var histMap = new Dictionary<Guid, JsonArray>(ids.Length);
            var payMap = new Dictionary<Guid, JsonArray>(ids.Length);

            await using (var hCmd = new NpgsqlCommand("""
                select id, created_at, created_by, service_order_id, from_status, to_status, notes, changed_at
                from active_service_order_status_history
                where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and service_order_id = any($2)
                order by service_order_id, changed_at, id
                """, conn, tx))
            {
                hCmd.Parameters.AddWithValue(caller.CompanyId);
                hCmd.Parameters.AddWithValue(ids);
                await using var r = await hCmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    var oid = r.GetGuid(3);
                    if (!histMap.TryGetValue(oid, out var arr)) histMap[oid] = arr = [];
                    arr.Add((JsonNode)new JsonObject
                    {
                        ["id"] = r.GetGuid(0).ToString(),
                        ["createdAt"] = r.GetFieldValue<DateTimeOffset>(1).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                        ["createdBy"] = r.IsDBNull(2) ? null : r.GetGuid(2).ToString(),
                        ["serviceOrderId"] = oid.ToString(),
                        ["fromStatus"] = r.IsDBNull(4) ? null : r.GetString(4),
                        ["toStatus"] = r.GetString(5),
                        ["notes"] = r.IsDBNull(6) ? null : r.GetString(6),
                        ["changedAt"] = r.GetFieldValue<DateTimeOffset>(7).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)
                    });
                }
            }

            await using (var pCmd = new NpgsqlCommand("""
                select p.id, p.service_order_id, p.payment_method_id, m.name, m.kind,
                       p.amount, p.installments, p.received_amount, p.authorization_code,
                       p.card_brand, p.pix_txid, p.first_due_date, p.notes
                from active_service_order_payment p
                join active_payment_method m on m.company_uuid = p.company_uuid and m.id = p.payment_method_id
                where p.tenant_id = public.core_tenant($1) and p.company_uuid = public.core_company($1) and p.service_order_id = any($2)
                order by p.service_order_id, p.id
                """, conn, tx))
            {
                pCmd.Parameters.AddWithValue(caller.CompanyId);
                pCmd.Parameters.AddWithValue(ids);
                await using var r = await pCmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    var oid = r.GetGuid(1);
                    if (!payMap.TryGetValue(oid, out var arr)) payMap[oid] = arr = [];
                    arr.Add((JsonNode)new JsonObject
                    {
                        ["id"] = r.GetGuid(0).ToString(),
                        ["paymentMethodId"] = r.GetGuid(2).ToString(),
                        ["paymentMethodName"] = r.GetString(3),
                        ["paymentMethodKind"] = r.GetString(4),
                        ["amount"] = FinanceLedgerService.Scale2(r.GetDecimal(5)).ToString("F2", CultureInfo.InvariantCulture),
                        ["installments"] = r.GetInt16(6),
                        ["receivedAmount"] = r.IsDBNull(7) ? null : FinanceLedgerService.Scale2(r.GetDecimal(7)).ToString("F2", CultureInfo.InvariantCulture),
                        ["authorizationCode"] = r.IsDBNull(8) ? null : r.GetString(8),
                        ["cardBrand"] = r.IsDBNull(9) ? null : r.GetString(9),
                        ["pixTxid"] = r.IsDBNull(10) ? null : r.GetString(10),
                        ["firstDueDate"] = r.IsDBNull(11) ? null : r.GetFieldValue<DateOnly>(11).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        ["notes"] = r.IsDBNull(12) ? null : r.GetString(12)
                    });
                }
            }

            foreach (var rec in records)
            {
                if (!rec.Id.HasValue) continue;
                rec.Preloaded = new ServiceOrderPreload(
                    histMap.TryGetValue(rec.Id.Value, out var h) ? h : [],
                    payMap.TryGetValue(rec.Id.Value, out var p) ? p : []);
            }
        }

        public void Present(CallerContext caller, CrudRecord record, JsonObject view, IServiceProvider services)
        {
            var images = services.GetService<ImageService>();
            var custPath = record.GetString("customerSignaturePath");
            var techPath = record.GetString("technicianSignaturePath");
            view["customerSignatureUrl"] = string.IsNullOrWhiteSpace(custPath) ? null : images?.UrlOf(custPath);
            view["technicianSignatureUrl"] = string.IsNullOrWhiteSpace(techPath) ? null : images?.UrlOf(techPath);
            view["overdue"] = IsOverdue(record.GetInstant("promisedAt"), record.GetString("status"));

            var pre = record.Preloaded as ServiceOrderPreload;
            view["history"] = pre?.History.DeepClone() ?? new JsonArray();
            view["payments"] = pre?.Payments.DeepClone() ?? new JsonArray();
        }

        public void WriteExtraProperties(CallerContext caller, CrudRecord record, Utf8JsonWriter writer, IServiceProvider? services)
        {
            var images = services?.GetService<ImageService>();
            var custPath = record.GetString("customerSignaturePath");
            var techPath = record.GetString("technicianSignaturePath");

            if (string.IsNullOrWhiteSpace(custPath) || images is null)
                writer.WriteNull("customerSignatureUrl");
            else
                writer.WriteString("customerSignatureUrl", images.UrlOf(custPath));

            if (string.IsNullOrWhiteSpace(techPath) || images is null)
                writer.WriteNull("technicianSignatureUrl");
            else
                writer.WriteString("technicianSignatureUrl", images.UrlOf(techPath));

            writer.WriteBoolean("overdue", IsOverdue(record.GetInstant("promisedAt"), record.GetString("status")));

            var pre = record.Preloaded as ServiceOrderPreload;
            writer.WritePropertyName("history");
            if (pre is not null) pre.History.WriteTo(writer);
            else { writer.WriteStartArray(); writer.WriteEndArray(); }

            writer.WritePropertyName("payments");
            if (pre is not null) pre.Payments.WriteTo(writer);
            else { writer.WriteStartArray(); writer.WriteEndArray(); }
        }
    }
}
