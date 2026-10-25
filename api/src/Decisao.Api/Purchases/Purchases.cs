using Decisao.Api.Core;
using Decisao.Api.Finance;
using Decisao.Api.Registers;
using Decisao.Api.Stock;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Purchases;

/// <summary>
/// Purchase order to a supplier (03 §7): draft → sent → partially_received/received (by the
/// confirmed receipts), or cancelled without confirmed receipts (04 §11.5).
/// </summary>
public sealed class PurchaseOrder : TenantModel, IPresentable
{
    [ReadOnlyApi]
    public long? Number { get; set; }

    // PC-000001
    [ReadOnlyApi]
    public string? Code { get; set; }

    [NotNull]
    public Guid? SupplierId { get; set; }

    [NotNull]
    public Guid? StoreId { get; set; }

    // Where the goods go; the default warehouse of the store when not given
    public Guid? WarehouseId { get; set; }

    // draft, sent, partially_received, received or cancelled
    [ReadOnlyApi]
    public string? Status { get; set; } = "draft";

    public DateOnly IssueDate { get; set; } = Clock.Today();

    public DateOnly? ExpectedDate { get; set; }

    public Guid? PaymentTermId { get; set; }

    // Σ round2(quantity × unitCost)
    [ReadOnlyApi, Precision(15, 2)]
    public decimal Subtotal { get; set; }

    // Σ discount of the items
    [ReadOnlyApi, Precision(15, 2)]
    public decimal DiscountAmount { get; set; }

    [NotNull, DecimalMin("0"), Digits(13, 2), Precision(15, 2)]
    public decimal? FreightAmount { get; set; } = 0m;

    [NotNull, DecimalMin("0"), Digits(13, 2), Precision(15, 2)]
    public decimal? OtherCosts { get; set; } = 0m;

    // subtotal − discountAmount + freightAmount + otherCosts
    [ReadOnlyApi, Precision(15, 2)]
    public decimal Total { get; set; }

    [Size(max: 5000)]
    public string? Notes { get; set; }

    [Size(max: 5000)]
    public string? InternalNotes { get; set; }

    [ReadOnlyApi]
    public DateTimeOffset? SentAt { get; set; }

    [ReadOnlyApi]
    public DateTimeOffset? CancelledAt { get; set; }

    [ReadOnlyApi]
    public string? CancelReason { get; set; }

    [NotEmpty, Size(max: 500), Valid]
    public List<PurchaseOrderItem> Items { get; set; } = [];

    public void Prepare() => Items.Sort((a, b) => a.Line.CompareTo(b.Line));
}

public sealed class PurchaseOrderItem : ChildModel
{
    // 1, 2, ...: the position in the order
    [ReadOnlyApi]
    public short Line { get; set; }

    [NotNull]
    public Guid? ProductId { get; set; }

    // Snapshot of the product name when blank
    [Size(max: 255)]
    public string? Description { get; set; }

    [Size(max: 60)]
    public string? SupplierSku { get; set; }

    [NotNull, DecimalMin("0", false), Digits(11, 4), Precision(15, 4)]
    public decimal? Quantity { get; set; }

    // Accumulated by the confirmed receipts
    [ReadOnlyApi, Precision(15, 4)]
    public decimal ReceivedQuantity { get; set; }

    [NotNull, DecimalMin("0"), Digits(11, 4), Precision(15, 4)]
    public decimal? UnitCost { get; set; }

    [NotNull, DecimalMin("0"), Digits(13, 2), Precision(15, 2)]
    public decimal? DiscountAmount { get; set; } = 0m;

    // round2(quantity × unitCost) − discountAmount
    [ReadOnlyApi, Precision(15, 2)]
    public decimal Total { get; set; }
}

/// <summary>
/// Receipt of goods from a supplier, of an order or on its own (03 §7): draft, then
/// confirmed (stock, costs and the order, 04 §11.5) or cancelled (reverses them).
/// </summary>
public sealed class PurchaseReceipt : TenantModel, IPresentable
{
    private string? invoiceKey;

    [ReadOnlyApi]
    public long? Number { get; set; }

    // REC-000001
    [ReadOnlyApi]
    public string? Code { get; set; }

    // null: a receipt without an order
    public Guid? PurchaseOrderId { get; set; }

    [NotNull]
    public Guid? SupplierId { get; set; }

    [NotNull]
    public Guid? WarehouseId { get; set; }

    // draft, confirmed or cancelled
    [ReadOnlyApi]
    public string? Status { get; set; } = "draft";

    // Invoice (NF-e) of the supplier
    [Size(max: 20)]
    public string? InvoiceNumber { get; set; }

    [Size(max: 5)]
    public string? InvoiceSeries { get; set; }

    [Pattern("[0-9]{44}", Message = "A chave de acesso tem 44 dígitos.")]
    public string? InvoiceKey
    {
        get => invoiceKey;
        set => invoiceKey = string.IsNullOrWhiteSpace(value) ? null : Documents.OnlyDigits(value);
    }

    public DateOnly? InvoiceDate { get; set; }

    [ReadOnlyApi]
    public DateTimeOffset? ReceivedAt { get; set; }

    [ReadOnlyApi, Precision(15, 2)]
    public decimal Subtotal { get; set; }

    [ReadOnlyApi, Precision(15, 2)]
    public decimal DiscountAmount { get; set; }

    [NotNull, DecimalMin("0"), Digits(13, 2), Precision(15, 2)]
    public decimal? FreightAmount { get; set; } = 0m;

    [NotNull, DecimalMin("0"), Digits(13, 2), Precision(15, 2)]
    public decimal? OtherCosts { get; set; } = 0m;

    [ReadOnlyApi, Precision(15, 2)]
    public decimal Total { get; set; }

    // On confirm, a payable title with the installments of paymentTermId
    [NotNull]
    public bool? GeneratePayable { get; set; } = true;

    public Guid? PaymentTermId { get; set; }

    // Category of the payable; "Compras de mercadorias" when not given
    public Guid? FinancialCategoryId { get; set; }

    [Size(max: 5000)]
    public string? Notes { get; set; }

    [NotEmpty, Size(max: 500), Valid]
    public List<PurchaseReceiptItem> Items { get; set; } = [];

    public void Prepare() => Items.Sort((a, b) => a.Id.CompareTo(b.Id));
}

public sealed class PurchaseReceiptItem : ChildModel
{
    // The item of the order it receives, when the receipt is of an order
    public Guid? PurchaseOrderItemId { get; set; }

    [NotNull]
    public Guid? ProductId { get; set; }

    // Snapshot of the product name when blank
    [Size(max: 255)]
    public string? Description { get; set; }

    [NotNull, DecimalMin("0", false), Digits(11, 4), Precision(15, 4)]
    public decimal? Quantity { get; set; }

    [NotNull, DecimalMin("0"), Digits(11, 4), Precision(15, 4)]
    public decimal? UnitCost { get; set; }

    [NotNull, DecimalMin("0"), Digits(13, 2), Precision(15, 2)]
    public decimal? DiscountAmount { get; set; } = 0m;

    // Share of the freight and other costs, by the value of the item
    [ReadOnlyApi, Precision(15, 2)]
    public decimal ApportionedCosts { get; set; }

    // round2(quantity × unitCost) − discountAmount
    [ReadOnlyApi, Precision(15, 2)]
    public decimal Total { get; set; }

    // On confirm, the product gets newSalePrice
    [NotNull]
    public bool? UpdateSalePrice { get; set; } = false;

    [DecimalMin("0"), Digits(13, 2), Precision(15, 2)]
    public decimal? NewSalePrice { get; set; }
}

public static class PurchasesSchema
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<PurchaseOrder>(e =>
        {
            e.UniqueInTenant(nameof(PurchaseOrder.Number));
            e.Property(o => o.Number).IsRequired();
            e.Property(o => o.Code).HasMaxLength(30).IsRequired();
            e.Property(o => o.Status).HasMaxLength(20).IsRequired();
            e.Property(o => o.WarehouseId).IsRequired();
            e.Property(o => o.CancelReason).HasMaxLength(1000);
            e.HasIndex(o => o.SupplierId);
            e.References<PurchaseOrder, Partner>(nameof(PurchaseOrder.SupplierId));
            e.References<PurchaseOrder, Store>(nameof(PurchaseOrder.StoreId));
            e.References<PurchaseOrder, Warehouse>(nameof(PurchaseOrder.WarehouseId));
            e.References<PurchaseOrder, PaymentTerm>(nameof(PurchaseOrder.PaymentTermId));
            e.Children(o => o.Items, "PurchaseOrderId");
        });
        model.Entity<PurchaseOrderItem>(e =>
        {
            e.Property(i => i.Description).IsRequired();
            e.References<PurchaseOrderItem, Product>(nameof(PurchaseOrderItem.ProductId));
        });
        model.Entity<PurchaseReceipt>(e =>
        {
            e.UniqueInTenant(nameof(PurchaseReceipt.Number));
            e.UniqueInTenant(nameof(PurchaseReceipt.InvoiceKey)).HasFilter("invoice_key is not null and status <> 'cancelled'");
            e.Property(r => r.Number).IsRequired();
            e.Property(r => r.Code).HasMaxLength(30).IsRequired();
            e.Property(r => r.Status).HasMaxLength(20).IsRequired();
            e.Property(r => r.InvoiceKey).HasMaxLength(44);
            e.HasIndex(r => r.PurchaseOrderId);
            e.References<PurchaseReceipt, PurchaseOrder>(nameof(PurchaseReceipt.PurchaseOrderId));
            e.References<PurchaseReceipt, Partner>(nameof(PurchaseReceipt.SupplierId));
            e.References<PurchaseReceipt, Warehouse>(nameof(PurchaseReceipt.WarehouseId));
            e.References<PurchaseReceipt, PaymentTerm>(nameof(PurchaseReceipt.PaymentTermId));
            e.References<PurchaseReceipt, FinancialCategory>(nameof(PurchaseReceipt.FinancialCategoryId));
            e.Children(r => r.Items, "ReceiptId");
        });
        model.Entity<PurchaseReceiptItem>(e =>
        {
            e.Property(i => i.Description).IsRequired();
            e.References<PurchaseReceiptItem, Product>(nameof(PurchaseReceiptItem.ProductId));
            e.References<PurchaseReceiptItem, PurchaseOrderItem>(nameof(PurchaseReceiptItem.PurchaseOrderItemId));
        });
    }
}

/// <summary>
/// Totals of the purchase documents (04 §11.1), always computed by the server: item
/// total = round2(quantity × unitCost) − discount; document total = subtotal − discounts
/// + freight + other costs. Money half up in 2 places, costs in 4.
/// </summary>
public static class PurchaseTotals
{
    public static async Task<Partner> RequireSupplier(AppDb db, Guid? supplierId)
    {
        var supplier = supplierId is { } id ? await db.Set<Partner>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == id) : null;
        if (supplier is null)
        {
            throw Problem.Validation("supplierId", "Fornecedor não encontrado.");
        }
        if (!supplier.IsSupplier || !supplier.Active)
        {
            throw Problem.Validation("supplierId", "O parceiro não é um fornecedor ativo.");
        }
        return supplier;
    }

    public static async Task<Product> RequireProduct(AppDb db, Guid? productId, int index) =>
        (productId is { } id ? await db.Set<Product>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == id) : null)
            ?? throw Problem.Validation($"items[{index}].productId", "Produto não encontrado.");

    public static decimal Gross(decimal quantity, decimal unitCost) => (quantity * unitCost).ToScale(2);

    public static decimal ItemTotal(int index, decimal quantity, decimal unitCost, decimal discount)
    {
        var gross = Gross(quantity, unitCost);
        if (discount > gross)
        {
            throw Problem.Validation($"items[{index}].discountAmount", "O desconto não pode ser maior que o valor do item.");
        }
        return (gross - discount).ToScale(2);
    }

    // Item totals, the share of freight and other costs, and the document totals
    public static void Totals(PurchaseReceipt receipt)
    {
        var subtotal = 0.00m;
        var discount = 0.00m;
        for (var i = 0; i < receipt.Items.Count; i++)
        {
            var item = receipt.Items[i];
            item.Total = ItemTotal(i, item.Quantity!.Value, item.UnitCost!.Value, item.DiscountAmount!.Value);
            subtotal += Gross(item.Quantity.Value, item.UnitCost.Value);
            discount += item.DiscountAmount.Value;
        }
        var shares = Apportion(receipt.FreightAmount!.Value + receipt.OtherCosts!.Value, receipt.Items, i => i.Total,
            i => i.Quantity!.Value);
        for (var i = 0; i < shares.Length; i++)
        {
            receipt.Items[i].ApportionedCosts = shares[i];
        }
        receipt.Subtotal = subtotal;
        receipt.DiscountAmount = discount;
        receipt.Total = subtotal - discount + receipt.FreightAmount.Value + receipt.OtherCosts.Value;
    }

    /// <summary>
    /// Splits amount between the items in proportion to their totals (by quantity when every
    /// total is zero); the last item gets the cents left by the rounding.
    /// </summary>
    public static decimal[] Apportion<T>(decimal amount, IReadOnlyList<T> items, Func<T, decimal> total, Func<T, decimal> quantity)
    {
        var shares = new decimal[items.Count];
        var @base = items.Sum(total);
        var weight = @base > 0 ? total : quantity;
        if (@base == 0)
        {
            @base = items.Sum(quantity);
        }
        var given = 0m;
        for (var i = 0; i < items.Count; i++)
        {
            shares[i] = i == items.Count - 1
                ? amount - given
                : Math.Round(amount * weight(items[i]) / @base, 2, MidpointRounding.AwayFromZero).ToScale(2);
            given += shares[i];
        }
        return shares;
    }

    // Cost of each unit received: (item total + its share of freight and other costs) / quantity
    public static decimal EntryCost(decimal total, decimal apportioned, decimal quantity) =>
        Math.Round((total + apportioned) / quantity, 4, MidpointRounding.AwayFromZero).ToScale(4);
}

public sealed class PurchaseOrderResource : DocumentResource<PurchaseOrder>
{
    public sealed class CancelRequest
    {
        [NotBlank, Size(max: 1000)]
        public string? Reason { get; set; }
    }

    protected override string Permission => "purchase_orders";

    protected override IReadOnlyList<string> SearchFields => ["Code", "Notes"];

    protected override string StatusOf(PurchaseOrder entity) => entity.Status!;

    protected override void Routes(RouteGroupBuilder group)
    {
        group.On<PurchaseOrderResource>("POST", "/{id}/send", r => r.Send()).ProducesTransition<PurchaseOrder>();
        group.On<PurchaseOrderResource>("POST", "/{id}/cancel", r => r.Cancel()).AcceptsJson<CancelRequest>()
            .ProducesTransition<PurchaseOrder>();
        group.On<PurchaseOrderResource>("POST", "/{id}/receive", r => r.Receive())
            .Produces<PurchaseReceipt>(StatusCodes.Status201Created).ProducesNotFound().ProducesConflict();
    }

    protected override async Task KeepReadOnly(PurchaseOrder entity, PurchaseOrder? existing)
    {
        if (existing is not null)
        {
            entity.Number = existing.Number;
            entity.Code = existing.Code;
            entity.Status = existing.Status;
            entity.SentAt = existing.SentAt;
            entity.CancelledAt = existing.CancelledAt;
            entity.CancelReason = existing.CancelReason;
        }
        else if (entity.Number is null)
        {
            var next = await Db.NextNumber("purchase_order");
            entity.Number = next.Number;
            entity.Code = next.Code;
            entity.Status = "draft";
            entity.SentAt = null;
            entity.CancelledAt = null;
            entity.CancelReason = null;
        }
    }

    protected override async Task ValidateDocument(PurchaseOrder entity, PurchaseOrder? existing)
    {
        await PurchaseTotals.RequireSupplier(Db, entity.SupplierId);
        if (!await Db.Set<Store>().AnyAsync(s => s.Id == entity.StoreId))
        {
            throw Problem.Validation("storeId", "Loja não encontrada.");
        }
        entity.WarehouseId ??= await Db.Set<Warehouse>().Where(w => w.StoreId == entity.StoreId && w.IsDefault)
                .Select(w => (Guid?)w.Id).FirstOrDefaultAsync()
            ?? throw Problem.Validation("warehouseId", "A loja não tem depósito padrão.");
        var warehouse = await new StockService(Db).RequireWarehouse(entity.WarehouseId, "warehouseId");
        if (warehouse.StoreId != entity.StoreId)
        {
            throw Problem.Validation("warehouseId", "O depósito deve ser da loja do pedido.");
        }
        if (entity.PaymentTermId is { } termId && !await Db.Set<PaymentTerm>().AnyAsync(t => t.Id == termId))
        {
            throw Problem.Validation("paymentTermId", "Condição de pagamento não encontrada.");
        }
        if (entity.ExpectedDate is { } expected && expected < entity.IssueDate)
        {
            throw Problem.Validation("expectedDate", "A previsão deve ser depois da emissão.");
        }
        var subtotal = 0.00m;
        var discount = 0.00m;
        for (var i = 0; i < entity.Items.Count; i++)
        {
            var item = entity.Items[i];
            var product = await PurchaseTotals.RequireProduct(Db, item.ProductId, i);
            item.Line = (short)(i + 1);
            item.Description = string.IsNullOrWhiteSpace(item.Description) ? product.Name : item.Description;
            item.ReceivedQuantity = 0m;
            item.Total = PurchaseTotals.ItemTotal(i, item.Quantity!.Value, item.UnitCost!.Value, item.DiscountAmount!.Value);
            subtotal += PurchaseTotals.Gross(item.Quantity.Value, item.UnitCost.Value);
            discount += item.DiscountAmount.Value;
        }
        entity.Subtotal = subtotal;
        entity.DiscountAmount = discount;
        entity.Total = subtotal - discount + entity.FreightAmount!.Value + entity.OtherCosts!.Value;
    }

    // draft → sent
    private Task<IResult> Send() => Transition("purchase_orders.approve", order =>
    {
        if (order.Status != "draft")
        {
            throw Problem.InvalidStatus(order.Status!, "enviar");
        }
        order.Status = "sent";
        order.SentAt = Clock.Now();
    });

    // Only without confirmed receipts; its draft receipts can no longer be confirmed
    private async Task<IResult> Cancel()
    {
        var cancel = await Required<CancelRequest>("cancel");
        return await Transition("purchase_orders.approve", order =>
        {
            if (order.Status != "draft" && order.Status != "sent")
            {
                throw Problem.InvalidStatus(order.Status!, "cancelar");
            }
            order.Status = "cancelled";
            order.CancelledAt = Clock.Now();
            order.CancelReason = cancel.Reason!.Trim();
        });
    }

    /// <summary>
    /// A draft receipt of what is still to be received, in the order's warehouse; the freight
    /// and other costs of the order come with the first receipt.
    /// </summary>
    private async Task<IResult> Receive()
    {
        var id = PathId();
        await Require("purchase_receipts.create");
        var receipt = await InTransaction(async () =>
        {
            if (!await Db.Lock<PurchaseOrder>(id))
            {
                throw Problem.NotFound();
            }
            var order = await Records.FirstAsync(o => o.Id == id);
            if (order.Status != "sent" && order.Status != "partially_received")
            {
                throw Problem.InvalidStatus(order.Status!, "receber");
            }
            var confirmed = await Db.Set<PurchaseReceipt>().AnyAsync(r => r.PurchaseOrderId == id && r.Status == "confirmed");
            var next = await Db.NextNumber("purchase_receipt");
            var receipt = new PurchaseReceipt
            {
                Id = Ids.New(),
                Number = next.Number,
                Code = next.Code,
                PurchaseOrderId = order.Id,
                SupplierId = order.SupplierId,
                WarehouseId = order.WarehouseId,
                PaymentTermId = order.PaymentTermId,
                FreightAmount = confirmed ? 0.00m : order.FreightAmount,
                OtherCosts = confirmed ? 0.00m : order.OtherCosts,
            };
            foreach (var orderItem in order.Items.OrderBy(i => i.Line))
            {
                var left = orderItem.Quantity!.Value - orderItem.ReceivedQuantity;
                if (left <= 0)
                {
                    continue;
                }
                receipt.Items.Add(new PurchaseReceiptItem
                {
                    Id = Ids.New(),
                    PurchaseOrderItemId = orderItem.Id,
                    ProductId = orderItem.ProductId,
                    Description = orderItem.Description,
                    Quantity = left,
                    UnitCost = orderItem.UnitCost,
                    // The discount of the order item, in proportion to what is left
                    DiscountAmount = Math.Round(orderItem.DiscountAmount!.Value * left / orderItem.Quantity.Value, 2,
                        MidpointRounding.AwayFromZero).ToScale(2),
                });
            }
            PurchaseTotals.Totals(receipt);
            Db.Add(receipt);
            return receipt;
        });
        return Core.Http.Created(Http, receipt,
            $"{Http.Request.Scheme}://{Http.Request.Host}{Http.Request.PathBase}/v1/purchase-receipts/{receipt.Id}");
    }
}

/// <summary>
/// Receipts of goods (04 §7, §11.5). Confirming moves the stock in at the cost of each item
/// with its share of freight and other costs, updates the product costs (and the sale price
/// when asked) and the received quantities of the order. The payable title of
/// generatePayable is made with them.
/// </summary>
public sealed class PurchaseReceiptResource : DocumentResource<PurchaseReceipt>
{
    protected override string Permission => "purchase_receipts";

    protected override IReadOnlyList<string> SearchFields => ["Code", "InvoiceNumber", "InvoiceKey"];

    protected override string StatusOf(PurchaseReceipt entity) => entity.Status!;

    protected override void Routes(RouteGroupBuilder group)
    {
        group.On<PurchaseReceiptResource>("POST", "/{id}/confirm", r => r.Confirm()).ProducesTransition<PurchaseReceipt>();
        group.On<PurchaseReceiptResource>("POST", "/{id}/cancel", r => r.Cancel()).ProducesTransition<PurchaseReceipt>();
    }

    protected override async Task KeepReadOnly(PurchaseReceipt entity, PurchaseReceipt? existing)
    {
        if (existing is not null)
        {
            entity.Number = existing.Number;
            entity.Code = existing.Code;
            entity.Status = existing.Status;
            entity.ReceivedAt = existing.ReceivedAt;
        }
        else if (entity.Number is null)
        {
            var next = await Db.NextNumber("purchase_receipt");
            entity.Number = next.Number;
            entity.Code = next.Code;
            entity.Status = "draft";
            entity.ReceivedAt = null;
        }
    }

    protected override async Task ValidateDocument(PurchaseReceipt entity, PurchaseReceipt? existing)
    {
        await PurchaseTotals.RequireSupplier(Db, entity.SupplierId);
        await new StockService(Db).RequireWarehouse(entity.WarehouseId, "warehouseId");
        if (entity.PaymentTermId is { } termId && !await Db.Set<PaymentTerm>().AnyAsync(t => t.Id == termId))
        {
            throw Problem.Validation("paymentTermId", "Condição de pagamento não encontrada.");
        }
        if (entity.FinancialCategoryId is { } categoryId)
        {
            var category = await Db.Set<FinancialCategory>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == categoryId);
            if (category is null || category.Kind != "expense")
            {
                throw Problem.Validation("financialCategoryId", "Informe uma categoria de despesa.");
            }
        }
        PurchaseOrder? order = null;
        if (entity.PurchaseOrderId is { } orderId)
        {
            order = await Db.Set<PurchaseOrder>().AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId)
                ?? throw Problem.Validation("purchaseOrderId", "Pedido de compra não encontrado.");
            if (order.SupplierId != entity.SupplierId)
            {
                throw Problem.Validation("supplierId", "O fornecedor deve ser o do pedido.");
            }
        }
        for (var i = 0; i < entity.Items.Count; i++)
        {
            var item = entity.Items[i];
            var product = await PurchaseTotals.RequireProduct(Db, item.ProductId, i);
            item.Description = string.IsNullOrWhiteSpace(item.Description) ? product.Name : item.Description;
            if (item.PurchaseOrderItemId is { } orderItemId)
            {
                var orderItem = order?.Items.FirstOrDefault(each => each.Id == orderItemId);
                if (orderItem is null || orderItem.ProductId != item.ProductId)
                {
                    throw Problem.Validation($"items[{i}].purchaseOrderItemId", "Item do pedido não encontrado para este produto.");
                }
            }
            if (item.UpdateSalePrice == true && item.NewSalePrice is null)
            {
                throw Problem.Validation($"items[{i}].newSalePrice", "Informe o novo preço de venda.");
            }
        }
        PurchaseTotals.Totals(entity);
    }

    // Stock in, costs and the order: draft → confirmed
    private Task<IResult> Confirm() => Transition("purchase_receipts.confirm", async receipt =>
    {
        if (receipt.Status != "draft")
        {
            throw Problem.InvalidStatus(receipt.Status!, "confirmar");
        }
        var order = await LockOrder(receipt);
        if (order is not null && order.Status != "sent" && order.Status != "partially_received")
        {
            throw Problem.Conflict("invalid_status", $"O pedido {order.Code} está em {order.Status} e não pode ser recebido.");
        }
        var stock = new StockService(Db);
        await stock.RequireWarehouse(receipt.WarehouseId, "warehouseId");
        receipt.Prepare();
        PurchaseTotals.Totals(receipt);
        if (order is not null)
        {
            Receive(order, receipt, 1);
        }
        var lines = new List<StockService.Line>();
        foreach (var item in receipt.Items)
        {
            var cost = PurchaseTotals.EntryCost(item.Total, item.ApportionedCosts, item.Quantity!.Value);
            lines.Add(new StockService.Line(item.ProductId!.Value, item.Quantity, cost));
            var product = await Db.Set<Product>().FirstAsync(p => p.Id == item.ProductId);
            product.CostPrice = cost;
            if (item.UpdateSalePrice == true)
            {
                product.SalePrice = item.NewSalePrice!.Value;
            }
        }
        await stock.Move(receipt.WarehouseId!.Value, StockMovement.In,
            StockService.Source.Of("purchase", "purchase_receipt", receipt.Id), lines, false);
        if (receipt.GeneratePayable == true)
        {
            await Payable(receipt);
        }
        receipt.Status = "confirmed";
        receipt.ReceivedAt = Clock.Now();
    });

    /// <summary>
    /// The payable of the receipt (04 §11.5): installments by the term from the invoice date
    /// (or today), in the category given or "Compras de mercadorias".
    /// </summary>
    private async Task Payable(PurchaseReceipt receipt)
    {
        var finance = new FinanceService(Db);
        var category = receipt.FinancialCategoryId ?? await finance.CategoryByCode(FinanceService.PurchasesCategory)
            ?? throw Problem.Validation("financialCategoryId", "Informe a categoria da conta a pagar.");
        if (receipt.Total <= 0)
        {
            return;
        }
        var start = receipt.InvoiceDate ?? Clock.Today();
        var term = receipt.PaymentTermId is { } termId
            ? await Db.Set<PaymentTerm>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == termId)
            : null;
        var dues = term is null ? [new FinanceService.Due(start, receipt.Total)] : FinanceService.Split(receipt.Total, term, start);
        var description = "Compra " + receipt.Code + (receipt.InvoiceNumber is null ? "" : $" (NF {receipt.InvoiceNumber})");
        var storeId = await Db.Set<Warehouse>().Where(w => w.Id == receipt.WarehouseId).Select(w => w.StoreId).FirstAsync();
        var title = await finance.CreateTitle("payable", receipt.SupplierId, description, category, storeId, "purchase_receipt",
            receipt.Id, dues, null);
        title.DocumentNumber = receipt.InvoiceNumber;
    }

    // A confirmed receipt takes its goods back out (409 insufficient_stock when they were used)
    private Task<IResult> Cancel() => Transition("purchase_receipts.confirm", async receipt =>
    {
        if (receipt.Status == "confirmed")
        {
            var order = await LockOrder(receipt);
            receipt.Prepare();
            if (order is not null)
            {
                Receive(order, receipt, -1);
            }
            // Exits take the current average cost (04 §11.2)
            var lines = receipt.Items
                .Select(item => new StockService.Line(item.ProductId!.Value, item.Quantity, null, "Cancelamento de " + receipt.Code))
                .ToList();
            await new StockService(Db).Move(receipt.WarehouseId!.Value, StockMovement.Out,
                StockService.Source.Of("reversal", "purchase_receipt", receipt.Id), lines, false);
            // The payable goes with it, unless something was paid (reverse it first)
            foreach (var title in await Db.Set<FinancialTitle>()
                .Where(t => t.SourceType == "purchase_receipt" && t.SourceId == receipt.Id).ToListAsync())
            {
                FinanceService.Cancel(title, "Cancelamento de " + receipt.Code);
            }
        }
        else if (receipt.Status != "draft")
        {
            throw Problem.InvalidStatus(receipt.Status!, "cancelar");
        }
        receipt.Status = "cancelled";
    });

    private async Task<PurchaseOrder?> LockOrder(PurchaseReceipt receipt)
    {
        if (receipt.PurchaseOrderId is not { } orderId)
        {
            return null;
        }
        await Db.Lock<PurchaseOrder>(orderId);
        return await Db.Set<PurchaseOrder>().FirstOrDefaultAsync(o => o.Id == orderId);
    }

    // Adds (sign 1) or takes back (sign -1) the received quantities of the order and updates its status
    private static void Receive(PurchaseOrder order, PurchaseReceipt receipt, int sign)
    {
        for (var i = 0; i < receipt.Items.Count; i++)
        {
            var item = receipt.Items[i];
            if (item.PurchaseOrderItemId is not { } orderItemId)
            {
                continue;
            }
            var orderItem = order.Items.First(each => each.Id == orderItemId);
            var received = orderItem.ReceivedQuantity + item.Quantity!.Value * sign;
            if (received > orderItem.Quantity)
            {
                throw Problem.Validation($"items[{i}].quantity",
                    $"Recebimento maior que o saldo do pedido ({StockService.Plain(orderItem.Quantity!.Value - orderItem.ReceivedQuantity)}).");
            }
            orderItem.ReceivedQuantity = Math.Max(received, 0m);
        }
        var all = order.Items.All(each => each.ReceivedQuantity >= each.Quantity);
        var any = order.Items.Any(each => each.ReceivedQuantity > 0);
        order.Status = all ? "received" : any ? "partially_received" : "sent";
    }
}
