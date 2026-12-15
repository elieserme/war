using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;
using Decisao.Api.Features.SalesOrders;

namespace Decisao.Api.Features.ServiceOrders;

/// <summary>A service order: changes (header, equipments, items) until it is completed; the status moves by the actions</summary>
[BodyName("entity")]
public sealed class ServiceOrderRequest : IHasId
{
    public Guid? Id { get; init; }
    public string? Priority { get; init; } = "normal";
    public Guid? CustomerId { get; init; }
    public string? ContactName { get; init; }
    public string? ContactPhone { get; init; }
    public Guid? StoreId { get; init; }

    /// <summary>The default warehouse of the store when not given</summary>
    public Guid? WarehouseId { get; init; }

    /// <summary>Assigned with POST /assign (or on create)</summary>
    public Guid? TechnicianId { get; init; }

    /// <summary>Who opened it when not given</summary>
    public Guid? AttendantId { get; init; }

    public string? ServiceLocation { get; init; } = "in_store";
    public JsonNode? ServiceAddress { get; init; }
    public DateTime? PromisedAt { get; init; }

    /// <summary>What the customer reported</summary>
    public string? ReportedIssue { get; init; }

    public string? Diagnosis { get; init; }
    public string? Solution { get; init; }
    public string? InternalNotes { get; init; }

    /// <summary>Printed</summary>
    public string? CustomerNotes { get; init; }

    /// <summary>Left out of a new order: the company's defaultWarrantyDays (02 §11)</summary>
    public int? WarrantyDays { get; init; }

    /// <summary>General discount</summary>
    public decimal? DiscountAmount { get; init; } = 0m;

    public decimal? OtherAmount { get; init; } = 0m;
    public Guid? PaymentTermId { get; init; }
    public List<EquipmentRequest>? Equipments { get; init; }
    public List<ServiceItemRequest>? Items { get; init; }

    /// <summary>The questionnaire of the opening; left out of a PUT, the answers stay</summary>
    public List<AnswerRequest>? Answers { get; init; }

    /// <summary>When the order was opened without connection (needs service_orders.offline)</summary>
    public DateTime? OfflineAt { get; init; }

    [JsonIgnore]
    public long? RestoredNumber { get; set; }

    [JsonIgnore]
    public string? RestoredCode { get; set; }
}

/// <summary>An equipment left for the service</summary>
public sealed class EquipmentRequest : IChildRequest
{
    public Guid? Id { get; init; }
    public string? EquipmentType { get; init; }
    public string? Brand { get; init; }
    public string? Model { get; init; }
    public string? SerialNumber { get; init; }
    public string? Imei { get; init; }
    public string? Accessories { get; init; }
    public string? Condition { get; init; }

    /// <summary>Unlock password or pattern: shown only to the technician (and view_all)</summary>
    public string? PasswordHint { get; init; }

    public string? Notes { get; init; }
}

/// <summary>A part (product) or a service (a product of kind service)</summary>
public sealed class ServiceItemRequest : IChildRequest
{
    public Guid? Id { get; init; }
    public Guid? ProductId { get; init; }
    public string? Description { get; init; }
    public decimal? Quantity { get; init; }

    /// <summary>The current price of the product when not given</summary>
    public decimal? UnitPrice { get; init; }

    public decimal? DiscountAmount { get; init; }
    public Guid? TechnicianId { get; init; }

    /// <summary>Of a part tracked by lot or serial (04 §6.3): the lots that leave, adding to the quantity; required to complete</summary>
    public List<Stock.LotInput?>? Lots { get; init; }
}

/// <summary>PUT /v1/service-orders/{id}/items</summary>
[BodyName("items")]
public sealed class ItemsBody
{
    public List<ServiceItemRequest>? Items { get; init; }
}

/// <summary>PUT /v1/service-orders/{id}/equipments</summary>
[BodyName("equipments")]
public sealed class EquipmentsBody
{
    public List<EquipmentRequest>? Equipments { get; init; }
}

[BodyName("assign")]
public sealed class AssignBody
{
    public Guid? TechnicianId { get; init; }
}

[BodyName("status")]
public sealed class StatusBody
{
    public string? Status { get; init; }
    public string? Notes { get; init; }
}

[BodyName("approval")]
public sealed class ApprovalBody
{
    public bool? Approved { get; init; }
    public string? ApprovedByName { get; init; }

    /// <summary>presencial, whatsapp, telefone, email</summary>
    public string? Channel { get; init; }
}

[BodyName("complete")]
public sealed class CompleteBody
{
    public string? Diagnosis { get; init; }
    public string? Solution { get; init; }
    public int? WarrantyDays { get; init; }
}

[BodyName("deliver")]
public sealed class DeliverBody
{
    public Guid? PaymentTermId { get; init; }

    /// <summary>PNG of the customer's signature, in base64</summary>
    public string? Signature { get; init; }

    public List<SalesOrderPaymentRequest>? Payments { get; init; }
}
