namespace Decisao.Domain.Commercial;

public sealed class ServiceOrderQuestion : CatalogRow
{
    public string Question { get; set; } = "";
    public string AnswerType { get; set; } = "text";
    public string[] Options { get; set; } = [];
    public bool Required { get; set; }
    public int Position { get; set; }
    public bool Active { get; set; } = true;
}

public sealed class ContractTemplate : CatalogRow
{
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public string Body { get; set; } = "";
}

public sealed class ServiceAsset : FinanceRow
{
    public Guid CustomerId { get; set; }
    public string EquipmentType { get; set; } = "";
    public string? SerialNumber { get; set; }
    public string? LicensePlate { get; set; }
    public string? Brand { get; set; }
    public string? Model { get; set; }
    public string? Imei { get; set; }
}

public sealed class WorkOrder : FinanceRow
{
    public long Number { get; set; }
    public Guid StoreId { get; set; }
    public Guid WarehouseId { get; set; }
    public Guid CustomerId { get; set; }
    public Guid AttendantId { get; set; }
    public Guid? TechnicianId { get; set; }
    public Guid? WarrantyOf { get; set; }
    public Guid? PaymentTermId { get; set; }
    public DateTime OpenedAt { get; set; } = DateTime.UtcNow;
    public DateTime? OfflineAt { get; set; }
    public DateTime? PromisedAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? DeliveredAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public DateOnly? WarrantyUntil { get; set; }
    public string Fingerprint { get; set; } = "";
    public string Status { get; set; } = "open";
    public string Priority { get; set; } = "normal";
    public int Revision { get; set; } = 1;
    public bool StockReserved { get; set; }
    public decimal Total { get; set; }
    public string Details { get; set; } = "{}";
    public string Lines { get; set; } = "[]";
    public string History { get; set; } = "[]";
    public string Payments { get; set; } = "[]";
}

public sealed class AssetVisit : FinanceRow
{
    public Guid AssetId { get; set; }
    public Guid WorkOrderId { get; set; }
}

public sealed class WorkEvidence : FinanceRow
{
    public Guid WorkOrderId { get; set; }
    public Guid ActorId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public int Revision { get; set; }
    public string Kind { get; set; } = "";
    public string MediaType { get; set; } = "";
    public byte[] Content { get; set; } = [];
}
