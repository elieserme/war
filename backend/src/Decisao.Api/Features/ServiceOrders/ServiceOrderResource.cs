using Decisao.Api.Infrastructure.Storage;
using System.Linq.Expressions;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Documents;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Stock;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.ServiceOrders;

/// <summary>
/// Service orders (04 §9, §11.4): open, diagnosed, approved by the customer, worked on,
/// completed (parts out of the stock) and delivered (money in), or cancelled. Without
/// service_orders.view_all a user sees only the orders assigned to or opened by them.
/// </summary>
public sealed class ServiceOrderResource : CrudResource<ServiceOrder, ServiceOrderRequest, ServiceOrderResponse>
{
    public const string EntityName = "ServiceOrder";
    public const string ViewAll = "service_orders.view_all";
    public const string ViewCost = "products.view_cost";

    public override string Route => "/v1/service-orders";
    public override string Entity => EntityName;
    public override string Permission => "service_orders";
    public override bool ClientIds => true;

    /// <summary>q is handled by the filter: it also looks in the customer and the equipments</summary>
    public override IReadOnlyCollection<string> Extra => ["q", "openedFrom", "openedTo", "promisedFrom", "promisedTo", "overdue"];

    protected override IEnumerable<ResourceField<ServiceOrder>> ListFields =>
    [
        ResourceField<ServiceOrder>.Of("number", e => e.Number),
        ResourceField<ServiceOrder>.Of("code", e => e.Code),
        ResourceField<ServiceOrder>.Of("status", e => e.Status),
        ResourceField<ServiceOrder>.Of("priority", e => e.Priority),
        ResourceField<ServiceOrder>.Of("customerId", e => e.CustomerId),
        ResourceField<ServiceOrder>.Of("contactName", e => e.ContactName),
        ResourceField<ServiceOrder>.Of("contactPhone", e => e.ContactPhone),
        ResourceField<ServiceOrder>.Of("storeId", e => e.StoreId),
        ResourceField<ServiceOrder>.Of("warehouseId", e => e.WarehouseId),
        ResourceField<ServiceOrder>.Of("technicianId", e => e.TechnicianId),
        ResourceField<ServiceOrder>.Of("attendantId", e => e.AttendantId),
        ResourceField<ServiceOrder>.Of("serviceLocation", e => e.ServiceLocation),
        ResourceField<ServiceOrder>.Of("openedAt", e => e.OpenedAt),
        ResourceField<ServiceOrder>.Of("promisedAt", e => e.PromisedAt),
        ResourceField<ServiceOrder>.Of("startedAt", e => e.StartedAt),
        ResourceField<ServiceOrder>.Of("completedAt", e => e.CompletedAt),
        ResourceField<ServiceOrder>.Of("deliveredAt", e => e.DeliveredAt),
        ResourceField<ServiceOrder>.Of("cancelledAt", e => e.CancelledAt),
        ResourceField<ServiceOrder>.Of("cancelReason", e => e.CancelReason),
        ResourceField<ServiceOrder>.Of("reportedIssue", e => e.ReportedIssue),
        ResourceField<ServiceOrder>.Of("diagnosis", e => e.Diagnosis),
        ResourceField<ServiceOrder>.Of("solution", e => e.Solution),
        ResourceField<ServiceOrder>.Of("internalNotes", e => e.InternalNotes),
        ResourceField<ServiceOrder>.Of("customerNotes", e => e.CustomerNotes),
        ResourceField<ServiceOrder>.Of("approvalStatus", e => e.ApprovalStatus),
        ResourceField<ServiceOrder>.Of("approvedAt", e => e.ApprovedAt),
        ResourceField<ServiceOrder>.Of("approvedByName", e => e.ApprovedByName),
        ResourceField<ServiceOrder>.Of("approvalChannel", e => e.ApprovalChannel),
        ResourceField<ServiceOrder>.Of("warrantyDays", e => e.WarrantyDays),
        ResourceField<ServiceOrder>.Of("warrantyUntil", e => e.WarrantyUntil),
        ResourceField<ServiceOrder>.Of("subtotalProducts", e => e.SubtotalProducts),
        ResourceField<ServiceOrder>.Of("subtotalServices", e => e.SubtotalServices),
        ResourceField<ServiceOrder>.Of("discountAmount", e => e.DiscountAmount),
        ResourceField<ServiceOrder>.Of("otherAmount", e => e.OtherAmount),
        ResourceField<ServiceOrder>.Of("total", e => e.Total),
        ResourceField<ServiceOrder>.Of("paidAmount", e => e.PaidAmount),
        ResourceField<ServiceOrder>.Of("stockReserved", e => e.StockReserved),
        ResourceField<ServiceOrder>.Of("salesOrderId", e => e.SalesOrderId),
        ResourceField<ServiceOrder>.Of("paymentTermId", e => e.PaymentTermId),
    ];

    public override IQueryable<ServiceOrder> Query(AppDbContext db) => db.ServiceOrders
        .Include(o => o.Equipment.OrderBy(e => e.Id))
        .Include(o => o.Items.OrderBy(i => i.Line).ThenBy(i => i.Id))
        .Include(o => o.Answers.OrderBy(a => a.Line).ThenBy(a => a.Id))
        .Include(o => o.StatusHistory.OrderBy(h => h.ChangedAt).ThenBy(h => h.Id))
        .Include(o => o.Payments.OrderBy(p => p.Id)).ThenInclude(p => p.Method)
        .AsSplitQuery();

    public override async Task Load(Sql sql, IReadOnlyList<ServiceOrder> records, CancellationToken ct)
    {
        await sql.Children(records, e => e.Equipment, nameof(ServiceOrderEquipment.ServiceOrderId), c => c.ServiceOrderId, "t.id", ct);
        await sql.Children(records, e => e.Items, nameof(ServiceOrderItem.ServiceOrderId), c => c.ServiceOrderId, "t.line, t.id", ct);
        await sql.Children(records, e => e.Answers, nameof(ServiceOrderAnswer.ServiceOrderId), c => c.ServiceOrderId, "t.line, t.id", ct);
        await sql.Children(records, e => e.StatusHistory, nameof(ServiceOrderStatusHistory.ServiceOrderId), c => c.ServiceOrderId, "t.changed_at, t.id", ct);
        await sql.Children(records, e => e.Payments, nameof(ServiceOrderPayment.ServiceOrderId), c => c.ServiceOrderId, "t.id", ct);
        var methods = records.SelectMany(o => o.Payments).Select(p => p.PaymentMethodId).Distinct().ToArray();
        if (methods.Length > 0)
        {
            var byId = (await sql.List<PaymentMethod>($"t.id = any({methods})", ct: ct)).ToDictionary(m => m.Id);
            foreach (var payment in records.SelectMany(o => o.Payments))
            {
                payment.Method = byId.GetValueOrDefault(payment.PaymentMethodId);
            }
        }
    }

    public override async Task SaveChildren(Sql sql, ServiceOrder record, ServiceOrder? stored, CancellationToken ct)
    {
        await sql.SaveChildren(stored?.Equipment, record.Equipment, c => c.ServiceOrderId = record.Id, ct);
        await sql.SaveChildren(stored?.Items, record.Items, c => c.ServiceOrderId = record.Id, ct);
        await sql.SaveChildren(stored?.Answers, record.Answers, c => c.ServiceOrderId = record.Id, ct);
        await sql.SaveChildren(stored?.StatusHistory, record.StatusHistory, h => h.Id, c => c.ServiceOrderId = record.Id, ct);
        await sql.SaveChildren(stored?.Payments, record.Payments, c => c.ServiceOrderId = record.Id, ct);
    }


    public override Expression<Func<ServiceOrder, bool>>? Visible(Caller caller)
    {
        var user = caller.UserId;
        var all = caller.Can(ViewAll);
        if (caller.StoreScope() is not { } stores)
        {
            return all ? null : o => o.TechnicianId == user || o.AttendantId == user;
        }
        return all ? o => stores.Contains(o.StoreId)
            : o => (o.TechnicianId == user || o.AttendantId == user) && stores.Contains(o.StoreId);
    }

    public override Action<SqlText>? Scope(Caller caller)
    {
        var user = caller.UserId;
        var all = caller.Can(ViewAll);
        if (caller.StoreScope() is not { } stores)
        {
            return all ? null : where => where.And($"(t.technician_id = {user} or t.attendant_id = {user})");
        }
        var ids = stores.ToArray();
        return all ? where => where.And($"t.store_id = any({ids})")
            : where => where.And($"(t.technician_id = {user} or t.attendant_id = {user}) and t.store_id = any({ids})");
    }

    public override bool SeesSnapshot(Caller caller, System.Text.Json.Nodes.JsonNode data) =>
        (caller.Can(ViewAll) || Holds(data, "technicianId", caller.UserId) || Holds(data, "attendantId", caller.UserId))
        && (caller.StoreScope() is not { } stores || Holds(data, "storeId", stores));

    public override Task FilterList(Sql sql, SqlText where, QueryParams parameters, Caller caller)
    {
        if (parameters.Date("openedFrom") is { } openedFrom)
        {
            where.And($"t.opened_at >= {Clock.StartOfDay(openedFrom)}");
        }
        if (parameters.Date("openedTo") is { } openedTo)
        {
            where.And($"t.opened_at < {Clock.StartOfDay(openedTo.AddDays(1))}");
        }
        if (parameters.Date("promisedFrom") is { } promisedFrom)
        {
            where.And($"t.promised_at >= {Clock.StartOfDay(promisedFrom)}");
        }
        if (parameters.Date("promisedTo") is { } promisedTo)
        {
            where.And($"t.promised_at < {Clock.StartOfDay(promisedTo.AddDays(1))}");
        }
        if (parameters.Flag("overdue"))
        {
            where.And($"t.promised_at < {Clock.Now()} and not (t.status = any({ServiceOrderFlows.Done}))");
        }
        if (parameters.Get("q")?.Trim() is { Length: > 0 } text)
        {
            var p = where.Param("%" + ListQuery.EscapeLike(text) + "%");
            string Like(string column) => ListQuery.Searched(column, p);
            where.Push($" and ({Like("t.code")} or {Like("t.contact_name")} or {Like("t.reported_issue")}"
                + $" or exists (select 1 from partner c where c.tenant_id = t.tenant_id and c.id = t.customer_id and {Like("c.name")})"
                + " or exists (select 1 from service_order_equipment e where e.tenant_id = t.tenant_id and e.service_order_id = t.id"
                + $" and ({Like("e.serial_number")} or {Like("e.imei")} or {Like("e.model")} or {Like("e.equipment_type")})))");
        }
        return Task.CompletedTask;
    }

    public static ServiceOrderResponse Snap(ServiceOrder e) => new(e.Id, e.Number, e.Code, e.Status, e.Priority, e.CustomerId,
        e.ContactName, e.ContactPhone, e.StoreId, e.WarehouseId, e.TechnicianId, e.AttendantId, e.ServiceLocation,
        e.ServiceAddress is null ? null : JsonNode.Parse(e.ServiceAddress), e.OpenedAt, e.PromisedAt, e.StartedAt, e.CompletedAt,
        e.DeliveredAt, e.CancelledAt, e.CancelReason, e.ReportedIssue, e.Diagnosis, e.Solution, e.InternalNotes, e.CustomerNotes,
        e.ApprovalStatus, e.ApprovedAt, e.ApprovedByName, e.ApprovalChannel, e.WarrantyDays, e.WarrantyUntil, e.SubtotalProducts,
        e.SubtotalServices, e.DiscountAmount, e.OtherAmount, e.Total, e.PaidAmount, e.StockReserved, e.CustomerSignaturePath,
        e.TechnicianSignaturePath, e.SalesOrderId, e.PaymentTermId,
        e.Equipment.OrderBy(x => x.Id).Select(x => new EquipmentResponse(x.Id, x.EquipmentType, x.Brand, x.Model, x.SerialNumber, x.Imei,
            x.Accessories, x.Condition, x.PasswordHint, x.Notes)).ToList(),
        e.Items.OrderBy(i => i.Line).ThenBy(i => i.Id).Select(i => new ServiceItemResponse(i.Id, i.Line, i.Kind, i.ProductId, i.Description,
            i.Quantity, i.UnitPrice, i.DiscountAmount, i.Total, i.UnitCost, i.TechnicianId, i.StockApplied,
            Stock.Lots.Views(i.Lots), i.ServiceCode)).ToList(),
        ImageUrls.Current?.Url(e.CustomerSignaturePath), ImageUrls.Current?.Url(e.TechnicianSignaturePath), ServiceOrderFlows.Overdue(e.PromisedAt, e.Status),
        e.StatusHistory.OrderBy(h => h.ChangedAt).ThenBy(h => h.Id).Select(h => new StatusEntry(h.Id, h.CreatedAt, h.CreatedBy,
            h.ServiceOrderId, h.FromStatus, h.ToStatus, h.Notes, h.ChangedAt)).ToList(),
        e.Answers.OrderBy(a => a.Line).ThenBy(a => a.Id).Select(a => new AnswerResponse(a.Id, a.Line, a.QuestionId, a.Question,
            a.AnswerType, a.Answer)).ToList(), e.OfflineAt,
        e.Payments.OrderBy(p => p.Id).Select(p => new ServicePaymentResponse(p.Id, p.PaymentMethodId, p.Method?.Name ?? "",
            p.Method?.Kind ?? "", p.Amount, p.Installments, p.ReceivedAmount, Blank(p.AuthorizationCode), Blank(p.CardBrand),
            Blank(p.PixTxid), p.FirstDueDate, Blank(p.Notes))).ToList());

    private static string? Blank(string? text) => string.IsNullOrEmpty(text) ? null : text;

    public override ServiceOrderResponse ToResponse(ServiceOrder e) => Snap(e);

    /// <summary>Passwords only for the technician (and view_all); costs need products.view_cost</summary>
    public static ServiceOrderResponse Hide(ServiceOrderResponse view, Caller caller)
    {
        if (!caller.Can(ViewAll) && view.TechnicianId != caller.UserId)
        {
            view = view with { Equipments = view.Equipments.Select(e => e with { PasswordHint = null }).ToList() };
        }
        if (!caller.Can(ViewCost))
        {
            view = view with { Items = view.Items.Select(i => i with { UnitCost = null }).ToList() };
        }
        return view;
    }

    public override ServiceOrderResponse Present(ServiceOrder entity, Caller caller) => Hide(Snap(entity), caller);

    public override object PresentHistory(JsonNode data, Caller caller) => Hide((ServiceOrderResponse)FromHistory(data), caller);

    public override ServiceOrderRequest FromSnapshot(JsonNode data)
    {
        var request = data.Deserialize(JsonConventions.Info<ServiceOrderRequest>())!;
        request.RestoredNumber = (long?)data["number"];
        request.RestoredCode = (string?)data["code"];
        return request;
    }

    public static void ApplyEquipment(EquipmentRequest r, ServiceOrderEquipment e)
    {
        e.EquipmentType = r.EquipmentType!.Trim();
        e.Brand = r.Brand;
        e.Model = r.Model;
        e.SerialNumber = r.SerialNumber;
        e.Imei = r.Imei;
        e.Accessories = r.Accessories;
        e.Condition = r.Condition;
        e.PasswordHint = r.PasswordHint;
        e.Notes = r.Notes;
    }

    public static void ApplyItem(ServiceItemRequest r, ServiceOrderItem i)
    {
        i.ProductId = r.ProductId!.Value;
        i.Description = r.Description ?? "";
        i.Quantity = ServiceOrderFlows.Round(r.Quantity!.Value, 4);
        i.DiscountAmount = r.DiscountAmount ?? 0;
        i.TechnicianId = r.TechnicianId;
        i.Lots = Stock.Lots.Raw(r.Lots);
        i.Kind = "product";
    }

    public override void Apply(ServiceOrderRequest r, ServiceOrder e, CrudContext context)
    {
        e.Priority = r.Priority!;
        e.CustomerId = r.CustomerId!.Value;
        e.ContactName = r.ContactName;
        e.ContactPhone = r.ContactPhone;
        e.StoreId = r.StoreId!.Value;
        e.WarehouseId = r.WarehouseId ?? Guid.Empty;
        e.TechnicianId = r.TechnicianId;
        e.AttendantId = r.AttendantId;
        e.ServiceLocation = r.ServiceLocation!;
        e.ServiceAddress = r.ServiceAddress?.ToJsonString();
        e.PromisedAt = r.PromisedAt?.ToUniversalTime();
        e.ReportedIssue = r.ReportedIssue!.Trim();
        e.Diagnosis = r.Diagnosis;
        e.Solution = r.Solution;
        e.InternalNotes = r.InternalNotes;
        e.CustomerNotes = r.CustomerNotes;
        e.WarrantyDays = r.WarrantyDays ?? 90;
        e.DiscountAmount = ServiceOrderFlows.Round(r.DiscountAmount!.Value);
        e.OtherAmount = ServiceOrderFlows.Round(r.OtherAmount!.Value);
        e.PaymentTermId = r.PaymentTermId;
        Children.Replace(e.Equipment, r.Equipments, ApplyEquipment);
        Children.Replace(e.Items, r.Items, ApplyItem);
        // A PUT without answers keeps them
        if (r.Answers is not null)
        {
            Children.Replace(e.Answers, r.Answers, (a, row) =>
            {
                row.QuestionId = a.QuestionId ?? Guid.Empty;
                row.Answer = a.Answer ?? "";
            });
        }
        e.OfflineAt = r.OfflineAt?.ToUniversalTime();
    }

    public override async Task Validate(CrudContext context, ServiceOrderRequest request, ServiceOrder record, ServiceOrder? existing)
    {
        var db = context.Db;
        var caller = context.Caller;
        caller.RequireStore(record.StoreId);
        var flows = context.Services.GetRequiredService<ServiceOrderFlows>();
        if (existing is null && request.WarrantyDays is null)
        {
            // The warranty the company chose, unless the order says its own (02 §11)
            record.WarrantyDays = (await Companies.CompanySettings.Load(db)).DefaultWarrantyDays;
        }
        if (existing is not null)
        {
            DocumentNumbers.RequireEditable(existing.Status, ServiceOrderFlows.Editable);
            record.OfflineAt = existing.OfflineAt;
            record.AttendantId = existing.AttendantId;
            // The technician changes by /assign
            record.TechnicianId = existing.TechnicianId;
        }
        else if (request is { RestoredNumber: { } n, RestoredCode: { } c })
        {
            (record.Number, record.Code) = (n, c);
        }
        else
        {
            (record.Number, record.Code) = await DocumentNumbers.Next(db, "service_order");
            record.Status = "open";
            if (request.AttendantId is null || !caller.Can(ViewAll))
            {
                record.AttendantId = caller.UserId;
            }
            if (record.TechnicianId is not null)
            {
                caller.Require("service_orders.assign");
            }
            record.OpenedAt = Clock.Now();
            if (record.OfflineAt is { } at)
            {
                // Opened without connection: who may (13 §1). A clock ahead of the server's is taken as now
                caller.Require("service_orders.offline");
                record.OfflineAt = record.OpenedAt = at > record.OpenedAt ? record.OpenedAt : at;
            }
            record.StartedAt = record.ApprovedAt = null;
            record.ApprovalStatus = record.ApprovedByName = record.ApprovalChannel = null;
            record.CustomerSignaturePath = record.TechnicianSignaturePath = null;
            record.SalesOrderId = null;
            record.StockReserved = false;
        }
        record.CompletedAt = record.DeliveredAt = record.CancelledAt = null;
        record.CancelReason = null;
        record.WarrantyUntil = null;
        record.PaidAmount = 0.00m;
        foreach (var item in record.Items)
        {
            item.UnitCost = 0.0000m;
            item.StockApplied = false;
        }
        var customer = await db.Partners.Where(p => p.Id == record.CustomerId).Select(p => new { p.Name, p.Active }).FirstOrDefaultAsync();
        if (customer is not { Active: true })
        {
            throw Problem.Invalid("customerId", "Cliente não encontrado.").ToException();
        }
        if (string.IsNullOrWhiteSpace(record.ContactName))
        {
            record.ContactName = customer.Name;
        }
        if (!await db.Stores.AnyAsync(s => s.Id == record.StoreId))
        {
            throw Problem.Invalid("storeId", "Loja não encontrada.").ToException();
        }
        if (record.WarehouseId == Guid.Empty)
        {
            record.WarehouseId = await db.Warehouses.Where(w => w.StoreId == record.StoreId && w.IsDefault).OrderBy(w => w.Id)
                .Select(w => (Guid?)w.Id).FirstOrDefaultAsync()
                ?? throw Problem.Invalid("warehouseId", "A loja não tem depósito padrão.").ToException();
        }
        await context.Services.GetRequiredService<StockService>().RequireWarehouse(record.WarehouseId, "warehouseId");
        if (!await db.Warehouses.AnyAsync(w => w.Id == record.WarehouseId && w.StoreId == record.StoreId))
        {
            throw Problem.Invalid("warehouseId", "O depósito deve ser da loja da OS.").ToException();
        }
        if (record.TechnicianId is { } technician)
        {
            await flows.RequireMember(technician, "technicianId");
        }
        if (record.PaymentTermId is { } term && !await db.PaymentTerms.AnyAsync(t => t.Id == term))
        {
            throw Problem.Invalid("paymentTermId", "Condição de pagamento não encontrada.").ToException();
        }
        await ServiceOrderAnswers.Check(db, record, existing is not null);
        await flows.Totals(record, request.Items?.Select(i => i.UnitPrice).ToList() ?? []);
        // While the work is on, the reservation follows the parts
        if (existing is { StockReserved: true })
        {
            var stored = await db.ServiceOrderItems.AsNoTracking().Where(i => i.ServiceOrderId == record.Id).ToListAsync();
            await flows.Release(existing.WarehouseId, stored);
            await flows.Reserve(record);
        }
    }

    public override Task AfterCreate(CrudContext context, ServiceOrder record)
    {
        context.Services.GetRequiredService<ServiceOrderFlows>().History(record, null, "open", null);
        return context.Sql.Insert(record.StatusHistory[^1]);
    }

    public override Task BeforeDelete(CrudContext context, ServiceOrder record) => record.Status == "open"
        ? Task.CompletedTask
        : throw Problem.Conflict("invalid_status", "Só uma OS aberta é excluída; cancele as demais.").ToException();
}
