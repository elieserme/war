using Decisao.Api.Auth;
using Decisao.Api.Core;
using Decisao.Api.Finance;
using Decisao.Api.Registers;
using Decisao.Api.Sales;
using Decisao.Api.Stock;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Service;

/// <summary>
/// A service order (03 §9): open, diagnosed, approved by the customer, worked on, completed
/// (parts out of the stock) and delivered (money in), or cancelled (04 §11.4).
/// </summary>
public sealed class ServiceOrder : TenantModel, IPresentable
{
    public static readonly string[] Done = ["completed", "delivered", "cancelled"];

    [ReadOnlyApi]
    public long? Number { get; set; }

    // OS-000001
    [ReadOnlyApi]
    public string? Code { get; set; }

    // open, diagnosing, awaiting_approval, approved, in_progress, awaiting_parts, completed, delivered, cancelled
    [ReadOnlyApi]
    public string? Status { get; set; } = "open";

    [NotNull, Pattern("low|normal|high|urgent")]
    public string? Priority { get; set; } = "normal";

    [NotNull]
    public Guid? CustomerId { get; set; }

    [Size(max: 255)]
    public string? ContactName { get; set; }

    [Size(max: 20)]
    public string? ContactPhone { get; set; }

    [NotNull]
    public Guid? StoreId { get; set; }

    // The default warehouse of the store when not given
    public Guid? WarehouseId { get; set; }

    // Assigned with POST /assign (or on create)
    public Guid? TechnicianId { get; set; }

    // Who opened it when not given
    public Guid? AttendantId { get; set; }

    [NotNull, Pattern("in_store|on_site|remote")]
    public string? ServiceLocation { get; set; } = "in_store";

    [Jsonb]
    public Dictionary<string, string>? ServiceAddress { get; set; }

    [ReadOnlyApi]
    public DateTimeOffset? OpenedAt { get; set; }

    public DateTimeOffset? PromisedAt { get; set; }

    [ReadOnlyApi]
    public DateTimeOffset? StartedAt { get; set; }

    [ReadOnlyApi]
    public DateTimeOffset? CompletedAt { get; set; }

    [ReadOnlyApi]
    public DateTimeOffset? DeliveredAt { get; set; }

    [ReadOnlyApi]
    public DateTimeOffset? CancelledAt { get; set; }

    [ReadOnlyApi]
    public string? CancelReason { get; set; }

    // What the customer reported
    [NotBlank, Size(max: 5000)]
    public string? ReportedIssue { get; set; }

    // Technical report
    [Size(max: 5000)]
    public string? Diagnosis { get; set; }

    // The work done
    [Size(max: 5000)]
    public string? Solution { get; set; }

    [Size(max: 5000)]
    public string? InternalNotes { get; set; }

    // Printed
    [Size(max: 5000)]
    public string? CustomerNotes { get; set; }

    // pending (awaiting the customer), approved or rejected
    [ReadOnlyApi]
    public string? ApprovalStatus { get; set; }

    [ReadOnlyApi]
    public DateTimeOffset? ApprovedAt { get; set; }

    [ReadOnlyApi]
    public string? ApprovedByName { get; set; }

    // presencial, whatsapp, telefone, email
    [ReadOnlyApi]
    public string? ApprovalChannel { get; set; }

    [NotNull, Min(0), Max(3650)]
    public int? WarrantyDays { get; set; } = 90;

    [ReadOnlyApi]
    public DateOnly? WarrantyUntil { get; set; }

    // Σ totals of the parts and of the services
    [ReadOnlyApi, Precision(15, 2)]
    public decimal SubtotalProducts { get; set; }

    [ReadOnlyApi, Precision(15, 2)]
    public decimal SubtotalServices { get; set; }

    // General discount
    [NotNull, DecimalMin("0"), Digits(13, 2), Precision(15, 2)]
    public decimal? DiscountAmount { get; set; } = 0m;

    [NotNull, DecimalMin("0"), Digits(13, 2), Precision(15, 2)]
    public decimal? OtherAmount { get; set; } = 0m;

    // subtotalProducts + subtotalServices − discountAmount + otherAmount
    [ReadOnlyApi, Precision(15, 2)]
    public decimal Total { get; set; }

    [ReadOnlyApi, Precision(15, 2)]
    public decimal PaidAmount { get; set; }

    // The parts are reserved while the work is on (in_progress, awaiting_parts)
    [ReadOnlyApi]
    public bool StockReserved { get; set; }

    [ReadOnlyApi]
    public string? CustomerSignaturePath { get; set; }

    [ReadOnlyApi]
    public string? TechnicianSignaturePath { get; set; }

    // When invoiced as a sale (not made by the API yet)
    [ReadOnlyApi]
    public Guid? SalesOrderId { get; set; }

    public Guid? PaymentTermId { get; set; }

    [Size(max: 50), Valid]
    public List<ServiceOrderEquipment> Equipments { get; set; } = [];

    [Size(max: 500), Valid]
    public List<ServiceOrderItem> Items { get; set; } = [];

    // The status history, filled when the order is answered
    [Transient, ReadOnlyApi]
    public List<ServiceOrderStatusHistory>? History { get; set; }

    public string? CustomerSignatureUrl => Images.UrlOf(CustomerSignaturePath);

    public string? TechnicianSignatureUrl => Images.UrlOf(TechnicianSignaturePath);

    // Promised for before now and not done yet
    public bool Overdue => PromisedAt is { } promised && promised < DateTimeOffset.UtcNow && !Done.Contains(Status);

    public void Prepare()
    {
        Equipments.Sort((a, b) => a.Id.CompareTo(b.Id));
        Items.Sort((a, b) => a.Line.CompareTo(b.Line));
    }
}

// An equipment left for the service (03 §9)
public sealed class ServiceOrderEquipment : ChildModel
{
    // Notebook, Celular, Ar-condicionado...
    [NotBlank, Size(max: 100)]
    public string? EquipmentType { get; set; }

    [Size(max: 100)]
    public string? Brand { get; set; }

    [Size(max: 100)]
    public string? Model { get; set; }

    [Size(max: 100)]
    public string? SerialNumber { get; set; }

    [Size(max: 20)]
    public string? Imei { get; set; }

    // "carregador, capa"
    [Size(max: 1000)]
    public string? Accessories { get; set; }

    // Condition when it came in
    [Size(max: 1000)]
    public string? Condition { get; set; }

    // Unlock password or pattern: shown only to the technician (and view_all)
    [Size(max: 255)]
    public string? PasswordHint { get; set; }

    [Size(max: 5000)]
    public string? Notes { get; set; }
}

// A part (product) or a service of the order; services are products of kind service
public sealed class ServiceOrderItem : ChildModel
{
    [ReadOnlyApi]
    public short Line { get; set; }

    // product or service: the kind of the product
    [ReadOnlyApi]
    public string? Kind { get; set; }

    [NotNull]
    public Guid? ProductId { get; set; }

    // Snapshot of the product name when blank
    [Size(max: 255)]
    public string? Description { get; set; }

    [NotNull, DecimalMin("0", false), Digits(11, 4), Precision(15, 4)]
    public decimal? Quantity { get; set; }

    // The current price of the product when not given
    [DecimalMin("0"), Digits(13, 2), Precision(15, 2)]
    public decimal? UnitPrice { get; set; }

    [DecimalMin("0"), Digits(13, 2), Precision(15, 2)]
    public decimal? DiscountAmount { get; set; } = 0m;

    [ReadOnlyApi, Precision(15, 2)]
    public decimal Total { get; set; }

    // Average cost when the part went out
    [ReadOnlyApi, Precision(15, 4)]
    public decimal? UnitCost { get; set; } = 0m;

    public Guid? TechnicianId { get; set; }

    // The part already left the stock (on completion)
    [ReadOnlyApi]
    public bool StockApplied { get; set; }
}

// A change of status of a service order, immutable (03 §9); not audited, as it is the history
public sealed class ServiceOrderStatusHistory : ITenantEntity
{
    public Guid Id { get; set; } = Ids.New();

    [Hidden]
    public string TenantId { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = Clock.Now();
    public Guid? CreatedBy { get; set; }
    public Guid ServiceOrderId { get; set; }
    public string? FromStatus { get; set; }
    public required string ToStatus { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset ChangedAt { get; set; } = Clock.Now();
}

public static class ServiceSchema
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<ServiceOrder>(e =>
        {
            e.UniqueInTenant(nameof(ServiceOrder.Number));
            e.Property(o => o.Number).IsRequired();
            e.Property(o => o.Code).HasMaxLength(30).IsRequired();
            e.Property(o => o.Status).HasMaxLength(20).IsRequired();
            e.Property(o => o.Priority).HasMaxLength(10).IsRequired();
            e.Property(o => o.ServiceLocation).HasMaxLength(10).IsRequired();
            e.Property(o => o.WarehouseId).IsRequired();
            e.Property(o => o.OpenedAt).IsRequired();
            e.Property(o => o.CancelReason).HasMaxLength(1000);
            e.Property(o => o.ApprovalStatus).HasMaxLength(10);
            e.Property(o => o.ApprovedByName).HasMaxLength(255);
            e.Property(o => o.ApprovalChannel).HasMaxLength(20);
            e.Property(o => o.CustomerSignaturePath).HasMaxLength(255);
            e.Property(o => o.TechnicianSignaturePath).HasMaxLength(255);
            e.HasIndex(o => o.Status);
            e.HasIndex(o => new { o.TechnicianId, o.Status });
            e.HasIndex(o => o.CustomerId);
            e.References<ServiceOrder, Partner>(nameof(ServiceOrder.CustomerId));
            e.References<ServiceOrder, Store>(nameof(ServiceOrder.StoreId));
            e.References<ServiceOrder, Warehouse>(nameof(ServiceOrder.WarehouseId));
            e.References<ServiceOrder, SalesOrder>(nameof(ServiceOrder.SalesOrderId));
            e.References<ServiceOrder, PaymentTerm>(nameof(ServiceOrder.PaymentTermId));
            e.Children(o => o.Equipments, "ServiceOrderId");
            e.Children(o => o.Items, "ServiceOrderId");
        });
        model.Entity<ServiceOrderEquipment>(e =>
        {
            e.HasIndex(q => q.SerialNumber);
            e.Property(q => q.EquipmentType).IsRequired();
        });
        model.Entity<ServiceOrderItem>(e =>
        {
            e.Property(i => i.Kind).HasMaxLength(10).IsRequired();
            e.Property(i => i.Description).IsRequired();
            e.Property(i => i.UnitPrice).IsRequired();
            e.Property(i => i.DiscountAmount).IsRequired();
            e.Property(i => i.UnitCost).IsRequired();
            e.References<ServiceOrderItem, Product>(nameof(ServiceOrderItem.ProductId));
        });
        model.Entity<ServiceOrderStatusHistory>(e =>
        {
            e.HasIndex(h => new { h.ServiceOrderId, h.ChangedAt });
            e.Property(h => h.FromStatus).HasMaxLength(20);
            e.Property(h => h.ToStatus).HasMaxLength(20);
            e.Property(h => h.Notes).HasMaxLength(1000);
            e.References<ServiceOrderStatusHistory, ServiceOrder>(nameof(ServiceOrderStatusHistory.ServiceOrderId));
        });
    }
}

/// <summary>
/// Service orders (04 §9, §11.4). The order changes (header, equipments, items) until it is
/// completed; the status moves by the actions, each one recorded in the history. Without
/// service_orders.view_all a user sees only the orders assigned to or opened by them.
/// </summary>
public sealed class ServiceOrderResource : DocumentResource<ServiceOrder>
{
    public const string ViewAll = "service_orders.view_all";
    public const string ViewCost = "products.view_cost";

    // What POST /status may do; approved, completed and delivered have their own actions
    private static readonly Dictionary<string, HashSet<string>> Transitions = new()
    {
        ["open"] = ["diagnosing", "in_progress", "cancelled"],
        ["diagnosing"] = ["awaiting_approval", "in_progress", "cancelled"],
        ["awaiting_approval"] = ["cancelled"],
        ["approved"] = ["in_progress", "cancelled"],
        ["in_progress"] = ["awaiting_parts", "cancelled"],
        ["awaiting_parts"] = ["in_progress", "cancelled"],
        ["completed"] = ["in_progress", "cancelled"],
    };

    private static readonly string[] Board = ["open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts",
        "completed"];

    public sealed class StatusRequest
    {
        [NotNull, Pattern("diagnosing|awaiting_approval|in_progress|awaiting_parts|cancelled")]
        public string? Status { get; set; }

        [Size(max: 1000)]
        public string? Notes { get; set; }
    }

    public sealed class AssignRequest
    {
        [NotNull]
        public Guid? TechnicianId { get; set; }
    }

    public sealed class ApprovalRequest
    {
        [NotNull]
        public bool? Approved { get; set; }

        [Size(max: 255)]
        public string? ApprovedByName { get; set; }

        [Pattern("presencial|whatsapp|telefone|email")]
        public string? Channel { get; set; }
    }

    public sealed class CompleteRequest
    {
        [Size(max: 5000)]
        public string? Diagnosis { get; set; }

        [Size(max: 5000)]
        public string? Solution { get; set; }

        [Min(0), Max(3650)]
        public int? WarrantyDays { get; set; }
    }

    public sealed class DeliverRequest
    {
        [Size(max: 20), Valid(ElementsNotNull = true)]
        public List<SalesOrderPayment?>? Payments { get; set; }

        public Guid? PaymentTermId { get; set; }

        // PNG of the customer's signature, in base64
        public string? Signature { get; set; }
    }

    public sealed class CancelRequest
    {
        [NotBlank, Size(max: 1000)]
        public string? Reason { get; set; }
    }

    public sealed class ItemsRequest
    {
        [NotNull, Size(max: 500), Valid(ElementsNotNull = true)]
        public List<ServiceOrderItem?>? Items { get; set; }
    }

    public sealed class EquipmentsRequest
    {
        [NotNull, Size(max: 50), Valid(ElementsNotNull = true)]
        public List<ServiceOrderEquipment?>? Equipments { get; set; }
    }

    public sealed record Card(Guid Id, string? Code, string? Priority, Guid? CustomerId, string? CustomerName, Guid? TechnicianId,
        DateTimeOffset? PromisedAt, bool Overdue, decimal Total);

    public sealed record Column(string Status, long Count, List<Card> Orders);

    /// <summary>The multipart body of PUT /{id}/signature (OpenAPI): kind customer or technician, and the image</summary>
    public sealed record SignatureUpload(string Kind, IFormFile File);

    protected override string Permission => "service_orders";

    // q is handled by Extra: it also looks in the customer and the equipments
    protected override ISet<string> ExtraParams =>
        new HashSet<string> { "q", "openedFrom", "openedTo", "promisedFrom", "promisedTo", "overdue" };

    protected override string StatusOf(ServiceOrder entity) => entity.Status!;

    protected override ISet<string> EditableStatuses =>
        new HashSet<string> { "open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts" };

    protected override void Routes(RouteGroupBuilder group)
    {
        group.On<ServiceOrderResource>("GET", "/board", r => r.BoardOf()).Produces<List<Column>>();
        group.On<ServiceOrderResource>("PUT", "/{id}/items", r => r.ReplaceItems()).AcceptsJson<ItemsRequest>()
            .ProducesTransition<ServiceOrder>();
        group.On<ServiceOrderResource>("PUT", "/{id}/equipments", r => r.ReplaceEquipments()).AcceptsJson<EquipmentsRequest>()
            .ProducesTransition<ServiceOrder>();
        group.On<ServiceOrderResource>("POST", "/{id}/assign", r => r.Assign()).AcceptsJson<AssignRequest>()
            .ProducesTransition<ServiceOrder>();
        group.On<ServiceOrderResource>("POST", "/{id}/status", r => r.MoveStatus()).AcceptsJson<StatusRequest>()
            .ProducesTransition<ServiceOrder>();
        group.On<ServiceOrderResource>("POST", "/{id}/approval", r => r.Approval()).AcceptsJson<ApprovalRequest>()
            .ProducesTransition<ServiceOrder>();
        group.On<ServiceOrderResource>("POST", "/{id}/complete", r => r.Complete()).AcceptsJson<CompleteRequest>()
            .ProducesTransition<ServiceOrder>();
        group.On<ServiceOrderResource>("POST", "/{id}/deliver", r => r.Deliver()).AcceptsJson<DeliverRequest>()
            .ProducesTransition<ServiceOrder>();
        group.On<ServiceOrderResource>("POST", "/{id}/cancel", r => r.CancelOrder()).AcceptsJson<CancelRequest>()
            .ProducesTransition<ServiceOrder>();
        group.On<ServiceOrderResource>("PUT", "/{id}/signature", r => r.Signature())
            .Accepts<SignatureUpload>("multipart/form-data").ProducesTransition<ServiceOrder>();
        group.On<ServiceOrderResource>("GET", "/{id}/print", r => r.Print()).Produces<PrintDocument>().ProducesNotFound();
    }

    protected override async Task<IQueryable<ServiceOrder>> Extra(IQueryable<ServiceOrder> query)
    {
        if (!await Can(ViewAll))
        {
            var user = UserId;
            query = query.Where(o => o.TechnicianId == user || o.AttendantId == user);
        }
        if (QueryDate("openedFrom") is { } openedFrom)
        {
            var start = StockQueries.StartOfDay(openedFrom);
            query = query.Where(o => o.OpenedAt >= start);
        }
        if (QueryDate("openedTo") is { } openedTo)
        {
            var end = StockQueries.StartOfDay(openedTo.AddDays(1));
            query = query.Where(o => o.OpenedAt < end);
        }
        if (QueryDate("promisedFrom") is { } promisedFrom)
        {
            var start = StockQueries.StartOfDay(promisedFrom);
            query = query.Where(o => o.PromisedAt >= start);
        }
        if (QueryDate("promisedTo") is { } promisedTo)
        {
            var end = StockQueries.StartOfDay(promisedTo.AddDays(1));
            query = query.Where(o => o.PromisedAt < end);
        }
        if (QueryBool("overdue"))
        {
            var now = DateTimeOffset.UtcNow;
            query = query.Where(o => o.PromisedAt < now && !ServiceOrder.Done.Contains(o.Status));
        }
        if (Query("q") is { } q && !string.IsNullOrWhiteSpace(q))
        {
            var like = "%" + Filters.EscapeLike(q.Trim().ToLowerInvariant()) + "%";
            var customers = Db.Set<Partner>().Where(p => EF.Functions.Like(p.Name!.ToLower(), like, Filters.Escape)).Select(p => p.Id);
            query = query.Where(o => EF.Functions.Like(o.Code!.ToLower(), like, Filters.Escape)
                || EF.Functions.Like(o.ContactName!.ToLower(), like, Filters.Escape)
                || EF.Functions.Like(o.ReportedIssue!.ToLower(), like, Filters.Escape)
                || customers.Contains(o.CustomerId!.Value)
                || o.Equipments.Any(q => EF.Functions.Like(q.SerialNumber!.ToLower(), like, Filters.Escape)
                    || EF.Functions.Like(q.Imei!.ToLower(), like, Filters.Escape)
                    || EF.Functions.Like(q.Model!.ToLower(), like, Filters.Escape)
                    || EF.Functions.Like(q.EquipmentType!.ToLower(), like, Filters.Escape)));
        }
        return query;
    }

    // Others' orders do not exist without view_all; passwords only for the technician; costs need view_cost
    protected override async Task Present(ServiceOrder entity)
    {
        await Visible(entity);
        var technician = await Can(ViewAll) || UserId == entity.TechnicianId;
        if (!technician)
        {
            entity.Equipments.ForEach(each => each.PasswordHint = null);
        }
        if (!await Can(ViewCost))
        {
            entity.Items.ForEach(each => each.UnitCost = null);
        }
        entity.History = await Db.Set<ServiceOrderStatusHistory>().AsNoTracking().Where(h => h.ServiceOrderId == entity.Id)
            .OrderBy(h => h.ChangedAt).ThenBy(h => h.Id).ToListAsync();
    }

    private async Task Visible(ServiceOrder order)
    {
        if (!await Can(ViewAll) && UserId != order.TechnicianId && UserId != order.AttendantId)
        {
            throw Problem.NotFound();
        }
    }

    protected override async Task KeepReadOnly(ServiceOrder entity, ServiceOrder? existing)
    {
        if (existing is not null)
        {
            await Visible(existing);
            entity.Number = existing.Number;
            entity.Code = existing.Code;
            entity.Status = existing.Status;
            entity.AttendantId = existing.AttendantId;
            // The technician changes by /assign
            entity.TechnicianId = existing.TechnicianId;
            entity.OpenedAt = existing.OpenedAt;
            entity.StartedAt = existing.StartedAt;
            entity.ApprovalStatus = existing.ApprovalStatus;
            entity.ApprovedAt = existing.ApprovedAt;
            entity.ApprovedByName = existing.ApprovedByName;
            entity.ApprovalChannel = existing.ApprovalChannel;
            entity.StockReserved = existing.StockReserved;
            entity.CustomerSignaturePath = existing.CustomerSignaturePath;
            entity.TechnicianSignaturePath = existing.TechnicianSignaturePath;
            entity.SalesOrderId = existing.SalesOrderId;
        }
        else if (entity.Number is null)
        {
            var next = await Db.NextNumber("service_order");
            entity.Number = next.Number;
            entity.Code = next.Code;
            entity.Status = "open";
            entity.AttendantId = entity.AttendantId is null || !await Can(ViewAll) ? UserId : entity.AttendantId;
            if (entity.TechnicianId is not null && !await Can("service_orders.assign"))
            {
                throw Problem.Forbidden("forbidden", "Permissão necessária: service_orders.assign");
            }
            entity.OpenedAt = Clock.Now();
            entity.StartedAt = null;
            entity.ApprovalStatus = null;
            entity.ApprovedAt = null;
            entity.ApprovedByName = null;
            entity.ApprovalChannel = null;
            entity.StockReserved = false;
            entity.CustomerSignaturePath = null;
            entity.TechnicianSignaturePath = null;
            entity.SalesOrderId = null;
        }
        entity.CompletedAt = null;
        entity.DeliveredAt = null;
        entity.CancelledAt = null;
        entity.CancelReason = null;
        entity.WarrantyUntil = null;
        entity.PaidAmount = 0m;
        entity.Items.ForEach(item =>
        {
            item.UnitCost = 0m;
            item.StockApplied = false;
        });
    }

    protected override async Task ValidateDocument(ServiceOrder entity, ServiceOrder? existing)
    {
        var customer = await Db.Set<Partner>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == entity.CustomerId);
        if (customer is null || !customer.Active)
        {
            throw Problem.Validation("customerId", "Cliente não encontrado.");
        }
        if (string.IsNullOrWhiteSpace(entity.ContactName))
        {
            entity.ContactName = customer.Name;
        }
        if (!await Db.Set<Store>().AnyAsync(s => s.Id == entity.StoreId))
        {
            throw Problem.Validation("storeId", "Loja não encontrada.");
        }
        entity.WarehouseId ??= await Db.Set<Warehouse>().Where(w => w.StoreId == entity.StoreId && w.IsDefault)
                .Select(w => (Guid?)w.Id).FirstOrDefaultAsync()
            ?? throw Problem.Validation("warehouseId", "A loja não tem depósito padrão.");
        var stock = new StockService(Db);
        var warehouse = await stock.RequireWarehouse(entity.WarehouseId, "warehouseId");
        if (warehouse.StoreId != entity.StoreId)
        {
            throw Problem.Validation("warehouseId", "O depósito deve ser da loja da OS.");
        }
        if (entity.TechnicianId is { } technicianId)
        {
            await RequireMember(technicianId, "technicianId");
        }
        if (entity.PaymentTermId is { } termId && !await Db.Set<PaymentTerm>().AnyAsync(t => t.Id == termId))
        {
            throw Problem.Validation("paymentTermId", "Condição de pagamento não encontrada.");
        }
        await Totals(entity);
        // While the work is on, the reservation follows the parts
        if (existing is not null && existing.StockReserved)
        {
            await stock.Release(existing.WarehouseId!.Value, Parts(existing));
            await stock.Reserve(entity.WarehouseId!.Value, Parts(entity));
        }
    }

    private async Task RequireMember(Guid userId, string field)
    {
        var member = await Db.Set<Membership>().AsNoTracking().IgnoreAutoIncludes().FirstOrDefaultAsync(m => m.UserId == userId);
        if (member is null || member.Status != Membership.ActiveStatus)
        {
            throw Problem.Validation(field, "O usuário não é um membro ativo da empresa.");
        }
    }

    // Item total = round2(quantity × price) − discount; subtotals by kind; total less the general discount
    private async Task Totals(ServiceOrder order)
    {
        var products = 0.00m;
        var services = 0.00m;
        for (var i = 0; i < order.Items.Count; i++)
        {
            var item = order.Items[i];
            var field = $"items[{i}]";
            var product = await Db.Set<Product>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == item.ProductId);
            if (product is null || !product.Active)
            {
                throw Problem.Validation(field + ".productId", "Produto não encontrado ou inativo.");
            }
            if (item.TechnicianId is { } technicianId)
            {
                await RequireMember(technicianId, field + ".technicianId");
            }
            item.Line = (short)(i + 1);
            item.Kind = product.Kind == "service" ? "service" : "product";
            item.Description = string.IsNullOrWhiteSpace(item.Description) ? product.Name : item.Description.Trim();
            item.UnitPrice ??= product.SalePrice;
            item.DiscountAmount ??= 0m;
            var gross = (item.Quantity!.Value * item.UnitPrice.Value).ToScale(2);
            if (item.DiscountAmount > gross)
            {
                throw Problem.Validation(field + ".discountAmount", "O desconto não pode ser maior que o valor do item.");
            }
            item.Total = gross - item.DiscountAmount.Value;
            if (item.Kind == "service")
            {
                services += item.Total;
            }
            else
            {
                products += item.Total;
            }
        }
        if (order.DiscountAmount > products + services)
        {
            throw Problem.Validation("discountAmount", "O desconto não pode ser maior que os itens.");
        }
        order.SubtotalProducts = products;
        order.SubtotalServices = services;
        order.Total = products + services - order.DiscountAmount!.Value + order.OtherAmount!.Value;
    }

    // The parts (products) not yet out of the stock
    private static List<StockService.Line> Parts(ServiceOrder order) => order.Items
        .Where(item => item.Kind == "product" && !item.StockApplied)
        .Select(item => new StockService.Line(item.ProductId!.Value, item.Quantity)).ToList();

    protected override async Task BeforeDelete(ServiceOrder existing)
    {
        await Visible(existing);
        if (existing.Status != "open")
        {
            throw Problem.Conflict("invalid_status", "Só uma OS aberta é excluída; cancele as demais.");
        }
        await Db.Set<ServiceOrderStatusHistory>().Where(h => h.ServiceOrderId == existing.Id).ExecuteDeleteAsync();
    }

    protected override Task AfterCreate(ServiceOrder entity)
    {
        History(entity, null, "open", null);
        return Task.CompletedTask;
    }

    private void History(ServiceOrder order, string? from, string to, string? notes)
    {
        if (order.Id == Guid.Empty)
        {
            order.Id = Ids.New();
        }
        Db.Add(new ServiceOrderStatusHistory
        {
            CreatedBy = UserId,
            ServiceOrderId = order.Id,
            FromStatus = from,
            ToStatus = to,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
        });
    }

    // Moves the status, recording it
    private void Move(ServiceOrder order, string to, string? notes)
    {
        var from = order.Status;
        order.Status = to;
        History(order, from, to, notes);
    }

    private async Task<IResult> ReplaceItems()
    {
        var items = await Required<ItemsRequest>("items");
        return await Replace(order => Fill(order.Items, items.Items!));
    }

    private async Task<IResult> ReplaceEquipments()
    {
        var equipments = await Required<EquipmentsRequest>("equipments");
        return await Replace(order => Fill(order.Equipments, equipments.Equipments!));
    }

    private static void Fill<T>(List<T> target, List<T?> given) where T : ChildModel
    {
        target.Clear();
        foreach (var each in given)
        {
            each!.Id = Ids.New();
            target.Add(each);
        }
    }

    // Changes a part of the order with the checks of a PUT
    private Task<IResult> Replace(Action<ServiceOrder> change) => Transition("service_orders.update", async order =>
    {
        await Visible(order);
        if (!EditableStatuses.Contains(order.Status!))
        {
            throw Problem.InvalidStatus(order.Status!, "alterar");
        }
        order.Prepare();
        var before = Parts(order);
        change(order);
        await Totals(order);
        if (order.StockReserved)
        {
            var stock = new StockService(Db);
            await stock.Release(order.WarehouseId!.Value, before);
            await stock.Reserve(order.WarehouseId!.Value, Parts(order));
        }
    });

    private async Task<IResult> Assign()
    {
        var assign = await Required<AssignRequest>("assign");
        return await Transition("service_orders.assign", async order =>
        {
            if (order.Status is "delivered" or "cancelled")
            {
                throw Problem.InvalidStatus(order.Status, "atribuir");
            }
            await RequireMember(assign.TechnicianId!.Value, "technicianId");
            order.TechnicianId = assign.TechnicianId;
        });
    }

    /// <summary>
    /// The transitions of 04 §11.4 that need no data: into in_progress the parts are
    /// reserved (and startedAt set the first time); reopening a completed order brings its
    /// parts back to the stock and needs service_orders.complete; cancelled is /cancel.
    /// </summary>
    private async Task<IResult> MoveStatus()
    {
        var status = await Required<StatusRequest>("status");
        if (status.Status == "cancelled")
        {
            return await Cancel(string.IsNullOrWhiteSpace(status.Notes) ? "Cancelada" : status.Notes);
        }
        return await Transition("service_orders.update", async order =>
        {
            await Visible(order);
            if (!Transitions.GetValueOrDefault(order.Status!, []).Contains(status.Status!))
            {
                throw Problem.Conflict("invalid_transition", $"A OS não vai de {order.Status} para {status.Status}.");
            }
            order.Prepare();
            var stock = new StockService(Db);
            if (order.Status == "completed")
            {
                await Require("service_orders.complete");
                await ReturnParts(order);
                order.CompletedAt = null;
                order.WarrantyUntil = null;
            }
            if (status.Status == "in_progress")
            {
                order.StartedAt ??= Clock.Now();
                if (!order.StockReserved)
                {
                    await stock.Reserve(order.WarehouseId!.Value, Parts(order));
                    order.StockReserved = true;
                }
            }
            if (status.Status == "awaiting_approval")
            {
                order.ApprovalStatus = "pending";
            }
            Move(order, status.Status!, status.Notes);
        });
    }

    // The customer's answer to the quote
    private async Task<IResult> Approval()
    {
        var approval = await Required<ApprovalRequest>("approval");
        return await Transition("service_orders.update", async order =>
        {
            await Visible(order);
            if (order.Status != "awaiting_approval")
            {
                throw Problem.InvalidStatus(order.Status!, "aprovar");
            }
            var approved = approval.Approved!.Value;
            order.ApprovalStatus = approved ? "approved" : "rejected";
            order.ApprovedAt = Clock.Now();
            order.ApprovedByName = approval.ApprovedByName;
            order.ApprovalChannel = approval.Channel;
            // Rejected, it stays waiting: it is completed with what was done (the diagnosis fee)
            if (approved)
            {
                Move(order, "approved", "Aprovada por " + (approval.ApprovedByName ?? "cliente"));
            }
            else
            {
                History(order, order.Status, order.Status!, "Orçamento recusado");
            }
        });
    }

    // Parts out of the stock: → completed
    private async Task<IResult> Complete()
    {
        var complete = await Required<CompleteRequest>("complete");
        return await Transition("service_orders.complete", async order =>
        {
            await Visible(order);
            var rejected = order.Status == "awaiting_approval" && order.ApprovalStatus == "rejected";
            if (order.Status != "in_progress" && !rejected)
            {
                throw Problem.InvalidStatus(order.Status!, "concluir");
            }
            order.Prepare();
            if (complete.Diagnosis is not null)
            {
                order.Diagnosis = complete.Diagnosis;
            }
            if (complete.Solution is not null)
            {
                order.Solution = complete.Solution;
            }
            if (complete.WarrantyDays is not null)
            {
                order.WarrantyDays = complete.WarrantyDays;
            }
            if (string.IsNullOrWhiteSpace(order.Diagnosis) && string.IsNullOrWhiteSpace(order.Solution))
            {
                throw Problem.Validation("solution", "Informe o diagnóstico ou a solução.");
            }
            var stock = new StockService(Db);
            if (order.StockReserved)
            {
                await stock.Release(order.WarehouseId!.Value, Parts(order));
                order.StockReserved = false;
            }
            var pieces = order.Items.Where(item => item.Kind == "product" && !item.StockApplied).ToList();
            var movements = await stock.Move(order.WarehouseId!.Value, StockMovement.Out,
                StockService.Source.Of("service_order", "service_order", order.Id),
                pieces.Select(item => new StockService.Line(item.ProductId!.Value, item.Quantity)).ToList(), false);
            for (var i = 0; i < pieces.Count; i++)
            {
                var item = pieces[i];
                item.UnitCost = movements[i]?.UnitCost
                    ?? (await Db.Set<Product>().FirstAsync(p => p.Id == item.ProductId)).AverageCost ?? 0m;
                item.StockApplied = true;
            }
            order.CompletedAt = Clock.Now();
            order.WarrantyUntil = Clock.Today().AddDays(order.WarrantyDays ?? 0);
            Move(order, "completed", null);
        });
    }

    // The parts that left the stock come back at the cost they left with
    private async Task ReturnParts(ServiceOrder order)
    {
        var applied = order.Items.Where(item => item.StockApplied).ToList();
        await new StockService(Db).Move(order.WarehouseId!.Value, StockMovement.In,
            StockService.Source.Of("service_order_return", "service_order", order.Id),
            applied.Select(item => new StockService.Line(item.ProductId!.Value, item.Quantity, item.UnitCost)).ToList(), false);
        applied.ForEach(item => item.StockApplied = false);
    }

    /// <summary>
    /// Delivers a completed order: payments covering the total or a payment term (one
    /// receivable), with the rules of the sale (04 §11.3), in the category of what weighs
    /// more (services or parts). The signature, when sent, is stored with it.
    /// </summary>
    private async Task<IResult> Deliver()
    {
        var id = PathId();
        var deliver = await Required<DeliverRequest>("deliver");
        await Require("service_orders.complete");
        byte[]? signature = null;
        if (!string.IsNullOrWhiteSpace(deliver.Signature))
        {
            try
            {
                signature = Convert.FromBase64String(System.Text.RegularExpressions.Regex.Replace(deliver.Signature,
                    "^data:image/[a-z]+;base64,", ""));
            }
            catch (FormatException)
            {
                throw Problem.Validation("signature", "A assinatura deve ser uma imagem PNG em base64.");
            }
        }
        async Task Work(ServiceOrder order)
        {
            await Visible(order);
            if (order.Status != "completed")
            {
                throw Problem.InvalidStatus(order.Status!, "entregar");
            }
            order.Prepare();
            var charge = new Charges.Charge("service_order", order.Id, "OS " + order.Code, order.CustomerId, order.StoreId!.Value,
                Clock.Today(), deliver.PaymentTermId ?? order.PaymentTermId, order.Total,
                order.SubtotalServices >= order.SubtotalProducts ? FinanceService.ServicesCategory : FinanceService.SalesCategory);
            var payments = deliver.Payments?.Select(p => p!).ToList() ?? [];
            var charges = new Charges(Db);
            if (payments.Count == 0 && order.Total > 0)
            {
                var term = charge.PaymentTermId is { } termId
                    ? await Db.Set<PaymentTerm>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == termId)
                    : null;
                if (term is null)
                {
                    throw Problem.Validation("payments", "Informe os pagamentos ou a condição de pagamento.");
                }
                await charges.Receivable(charge, term);
            }
            else if (payments.Count > 0)
            {
                await charges.Collect(charge, payments, await charges.Check(charge, payments));
            }
            order.PaidAmount = order.Total;
            order.DeliveredAt = Clock.Now();
            Move(order, "delivered", null);
        }
        if (signature is null)
        {
            return await Transition("service_orders.complete", Work);
        }
        await Service<Images>().Replace($"{CompanyId}/service-orders/{id}/signature", signature, key => InTransaction(async () =>
        {
            var order = await LockOrder(id);
            await Work(order);
            var previous = order.CustomerSignaturePath;
            order.CustomerSignaturePath = key;
            return previous;
        }));
        return Core.Http.Json(await Answer(id));
    }

    private async Task<ServiceOrder> LockOrder(Guid id)
    {
        if (!await Db.Lock<ServiceOrder>(id))
        {
            throw Problem.NotFound();
        }
        return await Records.FirstAsync(o => o.Id == id);
    }

    private async Task<IResult> CancelOrder()
    {
        var cancel = await Required<CancelRequest>("cancel");
        return await Cancel(cancel.Reason!);
    }

    // Any status before delivered → cancelled
    private Task<IResult> Cancel(string reason) => Transition("service_orders.cancel", async order =>
    {
        await Visible(order);
        if (order.Status is "delivered" or "cancelled")
        {
            throw Problem.InvalidStatus(order.Status, "cancelar");
        }
        order.Prepare();
        if (order.StockReserved)
        {
            await new StockService(Db).Release(order.WarehouseId!.Value, Parts(order));
            order.StockReserved = false;
        }
        await ReturnParts(order);
        order.CancelledAt = Clock.Now();
        order.CancelReason = reason.Trim();
        Move(order, "cancelled", order.CancelReason);
    });

    // PNG of the customer's or the technician's signature
    private async Task<IResult> Signature()
    {
        var id = PathId();
        await Require("service_orders.update");
        var kind = await FormValue("kind");
        if (kind is not ("customer" or "technician"))
        {
            throw Problem.Validation("kind", "Informe customer ou technician.");
        }
        var images = Service<Images>();
        var bytes = await images.ReadFile(await FileField());
        await images.Replace($"{CompanyId}/service-orders/{id}/signature", bytes, key => InTransaction(async () =>
        {
            var order = await LockOrder(id);
            await Visible(order);
            if (order.Status == "cancelled")
            {
                throw Problem.InvalidStatus(order.Status, "assinar");
            }
            string? previous;
            if (kind == "customer")
            {
                previous = order.CustomerSignaturePath;
                order.CustomerSignaturePath = key;
            }
            else
            {
                previous = order.TechnicianSignaturePath;
                order.TechnicianSignaturePath = key;
            }
            return previous;
        }));
        return Core.Http.Json(await Answer(id));
    }

    // The open orders by status, with the counts
    private async Task<IResult> BoardOf()
    {
        await RequireAction(".read");
        var all = await Can(ViewAll);
        var user = UserId;
        var columns = new List<Column>();
        foreach (var status in Board)
        {
            var orders = Db.Set<ServiceOrder>().AsNoTracking().IgnoreAutoIncludes().Where(o => o.Status == status);
            if (!all)
            {
                orders = orders.Where(o => o.TechnicianId == user || o.AttendantId == user);
            }
            var count = await orders.LongCountAsync();
            var rows = await (
                from o in orders
                join p in Db.Set<Partner>() on o.CustomerId equals p.Id
                orderby o.PromisedAt == null, o.PromisedAt, o.Number
                select new { Order = o, p.Name }).Take(50).ToListAsync();
            columns.Add(new Column(status, count, rows.Select(row => new Card(row.Order.Id, row.Order.Code, row.Order.Priority,
                row.Order.CustomerId, row.Name, row.Order.TechnicianId, row.Order.PromisedAt, row.Order.Overdue, row.Order.Total)).ToList()));
        }
        return Core.Http.Json(columns);
    }

    public sealed record PrintDocument(SalesPrint.Party? Company, SalesPrint.Party? Store, SalesPrint.Party? Customer,
        ServiceOrder Order, string TotalInWords);

    // The data of the printed order (entry and delivery)
    private async Task<IResult> Print()
    {
        var id = PathId();
        await RequireAction(".read");
        var order = await Answer(id);
        var partner = await Db.Set<Partner>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == order.CustomerId);
        var customer = partner is null
            ? null
            : new SalesPrint.Party(partner.Name, partner.Document, partner.Email, order.ContactPhone ?? partner.Phone, null);
        return Core.Http.Json(new PrintDocument(await SalesPrint.CompanyParty(Db, CompanyId), await SalesPrint.StoreParty(Db, order.StoreId),
            customer, order, SalesPrint.InWords(order.Total)));
    }
}
