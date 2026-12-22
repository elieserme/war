using Decisao.Api.Auth;
using System.Text.Json;

namespace Decisao.Api.Commercial;

internal sealed record WorkInput(Guid CustomerId, Guid StoreId, Guid? Id = null, Guid? WarehouseId = null,
    Guid? TechnicianId = null, Guid? AttendantId = null, string Priority = "normal", string ServiceLocation = "in_store",
    string? ContactName = null, string? ContactPhone = null, JsonElement? ServiceAddress = null,
    DateTimeOffset? PromisedAt = null, DateTimeOffset? OfflineAt = null, string? ReportedIssue = null,
    string? Diagnosis = null, string? Solution = null, string? InternalNotes = null, string? CustomerNotes = null,
    int? WarrantyDays = null, decimal DiscountAmount = 0, decimal OtherAmount = 0, Guid? PaymentTermId = null,
    Equipment[]? Equipments = null, WorkItem[]? Items = null, Answer[]? Answers = null, Guid? WarrantyOf = null);
internal sealed record Equipment(string? EquipmentType = null, Guid? Id = null, Guid? AssetId = null, string? Brand = null,
    string? Model = null, string? SerialNumber = null, string? Imei = null, string? Accessories = null,
    string? Condition = null, string? Notes = null, string? LicensePlate = null, int? Mileage = null, string? PasswordHint = null);
internal sealed record WorkItem(Guid ProductId, decimal Quantity, Guid? Id = null, decimal? UnitPrice = null,
    decimal? DiscountAmount = null, Guid? TechnicianId = null, Batch[]? Lots = null, Guid? VariantId = null,
    Guid? PackageId = null, decimal? CommissionPercent = null, string? Description = null);
internal sealed record Answer(Guid QuestionId, Guid? Id = null)
{
    [System.Text.Json.Serialization.JsonPropertyName("answer")]
    public string? Value { get; init; }
}
internal sealed record WorkAction(string? Status = null, string? Notes = null, Guid? TechnicianId = null,
    bool? Approved = null, string? ApprovedByName = null, string? Channel = null, string? Diagnosis = null,
    string? Solution = null, int? WarrantyDays = null, string? Reason = null, Tender[]? Payments = null,
    Guid? PaymentTermId = null, WorkItem[]? Items = null, Equipment[]? Equipments = null,
    int? Revision = null, Guid? Id = null, DateTimeOffset? OfflineAt = null, string? Signature = null);
internal sealed record AnswerCopy(Guid Id, int Line, Guid QuestionId, string Question, string AnswerType, string Answer);
internal sealed record LineInfo(Guid Id, string Kind, Guid? TechnicianId, string? ServiceCode, bool ExplicitTechnician, bool ExplicitRate);
internal sealed record WorkDetails(string CustomerName, string? CustomerEmail, string? CustomerDocument,
    string ContactName, string? ContactPhone, string ServiceLocation, JsonElement? ServiceAddress,
    string ReportedIssue, string? Diagnosis, string? Solution, string? InternalNotes, string? CustomerNotes,
    int WarrantyDays, decimal DiscountAmount, decimal OtherAmount, Equipment[] Equipments, AnswerCopy[] Answers,
    LineInfo[] Info, string ContractName, string ContractBody, string StoreName, string? ApprovalStatus = null,
    string? ApprovedByName = null, string? ApprovalChannel = null, DateTime? ApprovedAt = null,
    string? CancelReason = null, Guid? SalesOrderId = null);
internal sealed record WorkEvent(Guid Id, Guid CreatedBy, string? FromStatus, string ToStatus, string? Notes,
    DateTime ChangedAt, int Revision, string? Quote, string? Hash, string? Decision, string? Signer, string? Channel);

internal static class ServiceRoutes
{
    /// <summary>Maps intake, workflow, evidence and work order query endpoints.</summary>
    public static void MapWorkOrders(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/service-orders");
        group.MapGet("", (AuthFlow f) => f.Commercial.WorkOrder.WorkList());
        group.MapGet("/board", (AuthFlow f) => f.Commercial.WorkOrder.WorkList(board: true));
        group.MapGet("/{id:guid}", (AuthFlow f, Guid id) => f.Commercial.WorkOrder.WorkList(id));
        group.MapGet("/{id:guid}/print", (AuthFlow f, Guid id) => f.Commercial.WorkOrder.WorkList(id, print: true));
        group.MapGet("/{id:guid}/quotes", (AuthFlow f, Guid id) => f.Commercial.WorkOrder.WorkQuotes(id));
        group.MapPost("", (AuthFlow f, WorkInput body) => f.Commercial.WorkOrder.SaveWork(body));
        group.MapPut("/{id:guid}", (AuthFlow f, Guid id, WorkInput body) => f.Commercial.WorkOrder.SaveWork(body, id));
        foreach (var step in new[] { "assign", "status", "approval", "complete", "deliver", "cancel" })
            group.MapPost("/{id:guid}/" + step, (AuthFlow f, Guid id, WorkAction body) => f.Commercial.WorkOrder.WorkStep(id, step, body));
        foreach (var step in new[] { "items", "equipments" })
            group.MapPut("/{id:guid}/" + step, (AuthFlow f, Guid id, WorkAction body) => f.Commercial.WorkOrder.WorkStep(id, step, body));
        api.MapGet("/service-assets", (AuthFlow f) => f.Commercial.WorkOrder.Assets());
        api.MapGet("/service-assets/{assetId:guid}/history", (AuthFlow f, Guid assetId) => f.Commercial.WorkOrder.WorkList(assetId: assetId));
        api.MapGet("/reports/technician-commissions", (AuthFlow f) => f.Commercial.WorkOrder.TechnicianReport());
        group.MapPost("/{id:guid}/attachments", (AuthFlow f, Guid id) => f.Commercial.WorkOrder.AddEvidence(id, false));
        group.MapPut("/{id:guid}/signature", (AuthFlow f, Guid id) => f.Commercial.WorkOrder.AddEvidence(id, true));
        group.MapGet("/{id:guid}/attachments", (AuthFlow f, Guid id) => f.Commercial.WorkOrder.Evidence(id));
        group.MapGet("/{id:guid}/attachments/{file:guid}", (AuthFlow f, Guid id, Guid file) => f.Commercial.WorkOrder.Evidence(id, file));
        group.MapGet("/{id:guid}/conflicts", (AuthFlow f, Guid id) => f.Commercial.WorkOrder.Evidence(id, conflicts: true));
    }
}
