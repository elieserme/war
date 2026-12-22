using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed partial class WorkOrderService
{
    /// <summary>Clears approval when the estimate it covered is no longer current.</summary>
    private static void InvalidateApproval(WorkOrder w, ref WorkDetails details)
    {
        w.Revision++;
        details = details with { ApprovalStatus = null, ApprovedByName = null, ApprovedAt = null, ApprovalChannel = null };
    }

    /// <summary>Adds a workflow transition to the work order history.</summary>
    private void RecordStep(WorkOrder w, string? previous, string next, WorkAction? body,
        string? fingerprint = null, bool quote = false, string? decision = null)
    {
        var history = Parse<WorkEvent>(w.History);
        var step = new WorkEvent(body?.Id ?? Ids.New(),db.Scope.ActorId,previous,next,body?.Notes ?? body?.Reason,
            DateTime.UtcNow,w.Revision,quote ? Serialize(new { w.Total, Lines = Parse<SoldLine>(w.Lines),
                Details = Details(w) }) : null,fingerprint,decision,body?.ApprovedByName,body?.Channel);
        w.Status = next;
        w.History = Serialize(history.Append(step));
    }

    /// <summary>Coordinates parts reservations with the current workflow transition.</summary>
    private async Task Parts(WorkOrder w, string action)
    {
        var stock = AsSale(w);
        await salesService.SaleStock(stock,action);
        w.Lines = stock.Lines;
        w.StockReserved = action == "hold" && Parse<SoldLine>(w.Lines).Any(x => x.Stock);
    }

    /// <summary>Completes delivery and reconciles charges with the linked sale.</summary>
    private async Task Deliver(WorkOrder w, WorkAction body)
    {
        var details = Details(w);
        if (body.Signature != null) throw Invalid("signature");
        if (w.Total > 0)
        {
            var sale = AsSale(w);
            sale.Id = Ids.New();
            sale.Channel = "counter";
            sale.Number = 1 + (await Finance<Sale>().MaxAsync(x => (long?)x.Number,Ct) ?? 0);
            sale.SellerId = w.AttendantId;
            sale.CustomerName = details.CustomerName;
            sale.CustomerDocument = details.CustomerDocument;
            sale.Fingerprint = SalesHash(body);
            sale.Total = w.Total;
            sale.OtherAmount = details.OtherAmount;
            sale.GeneralDiscountAmount = details.DiscountAmount;
            var lines = Parse<SoldLine>(w.Lines);
            sale.DiscountAmount = details.DiscountAmount + lines.Sum(x => x.Discount);
            sale.Subtotal = sale.Total + sale.DiscountAmount - sale.OtherAmount;
            Book(sale);
            // A delivery either supplies payment lines or creates a term-based title. Accepting both would bill the work twice.
            if (body.Payments is { Length: > 0 })
            {
                if (body.PaymentTermId != null) throw Invalid("payments");
                await salesService.FinishSale(sale,body.Payments);
            }
            else
            {
                var termId = body.PaymentTermId ?? w.PaymentTermId ?? throw Invalid("payments");
                var term = await Find<PaymentTerm>(termId);
                if (!term.Active) throw Invalid("paymentTermId");
                var title = await financeService.Recognize(new FinanceTitle { SaleId = sale.Id, ServiceOrderId = w.Id,
                    StoreId = w.StoreId, PartnerId = w.CustomerId, Description = "Serviço " + JobCode(w),
                    DocumentNumber = JobCode(w), Kind = "receivable", TotalAmount = w.Total, IssueDate = Today, CompetenceDate = Today });
                var amounts = Shares(w.Total,term.Installments.Select(i => i.Percent).ToArray());
                for (int i = 0; i < amounts.Length; i++)
                {
                    if (amounts[i] <= 0) throw Invalid("installments");
                    Book(new Installment { TitleId = title.Id, Number = i + 1, Amount = amounts[i],
                        DueDate = Today.AddDays(term.Installments[i].Days) });
                }
                w.PaymentTermId = termId;
                sale.Status = "completed";
                sale.CompletedAt = DateTime.UtcNow;
            }
            w.Payments = sale.Payments;
            w.Details = Serialize(details with { SalesOrderId = sale.Id });
        }
        else if (body.Payments is { Length: > 0 }) throw Invalid("payments");
        w.DeliveredAt = DateTime.UtcNow;
    }

    /// <summary>Checks the permitted transition before updating the work order.</summary>
    internal async Task<IResult> WorkStep(Guid id, string action, WorkAction body)
    {
        if (action == "status" && body.Status == "cancelled") action = "cancel";
        Require("service_orders." + (action switch { "assign" => "assign", "complete" or "deliver" => "complete",
            "cancel" => "cancel", _ => "update" }));
        await Lock();
        var w = await Job(id);
        var hash = SalesHash(new { action,body });
        if (body.Id is Guid key)
        {
            if (!Ids.IsV7(key)) throw Invalid("id");
            if (Parse<WorkEvent>(w.History).SingleOrDefault(e => e.Id == key) is { } old)
            {
                if (hash != old.Hash || old.CreatedBy != db.Scope.ActorId) throw Conflict("operation_conflict");
                return Results.Ok(WorkView(w));
            }
        }
        if (body.OfflineAt.HasValue)
        {
            Require("service_orders.offline");
            if (body.Id == null || body.Revision == null || body.OfflineAt > DateTimeOffset.UtcNow.AddMinutes(5)) throw Invalid("offlineAt");
            if (w.Status is "cancelled" or "delivered" || body.Revision != w.Revision)
                return await RetainConflict(w,action,body);
        }
        if (body.Revision != null && body.Revision != w.Revision) throw Conflict("stale_quote");
        if (w.Status is "cancelled" or "delivered") throw Conflict();
        var previous = w.Status;
        var next = previous;
        var details = Details(w);
        var quote = false;
        string? decision = null;
        switch (action)
        {
            case "assign":
                if (previous == "completed") throw Conflict();
                var user = body.TechnicianId ?? throw Invalid("technicianId");
                var assigned = await Technician(user,w.StoreId);
                var lines = Parse<SoldLine>(w.Lines);
                for (int i = 0; i < lines.Length; ++i)
                {
                    var info = details.Info[i];
                    if (info.ExplicitTechnician) continue;
                    details.Info[i] = info with { TechnicianId = user };
                    if (!info.ExplicitRate) lines[i] = lines[i] with { CommissionPercent = assigned.CommissionPercent };
                }
                w.Lines = Serialize(lines);
                w.TechnicianId = user;
                break;
            case "items" or "equipments":
                if (previous == "completed") throw Conflict();
                if (w.StockReserved) await Parts(w,"release");
                if (action == "items") details = await PriceJob(w,details,body.Items ?? throw Invalid("items"));
                else
                {
                    if (w.WarrantyOf != null) throw Conflict("warranty_asset_locked");
                    details = details with { Equipments = await Identify(w,body.Equipments ?? throw Invalid("equipments")) };
                }
                InvalidateApproval(w,ref details);
                if (previous is "approved" or "awaiting_approval" or "in_progress" or "awaiting_parts")
                {
                    next = "awaiting_approval";
                    quote = true;
                }
                break;
            case "status":
                next = body.Status ?? throw Invalid("status");
                if ((previous,next) is not (("open","diagnosing" or "in_progress") or
                    ("diagnosing","awaiting_approval" or "in_progress") or ("approved","in_progress") or
                    ("in_progress","awaiting_parts") or ("awaiting_parts","in_progress"))) throw Conflict();
                if (next == "awaiting_approval") quote = true;
                if (next == "in_progress")
                {
                    if (!w.StockReserved) await Parts(w,"hold");
                    w.StartedAt ??= DateTime.UtcNow;
                }
                break;
            case "approval":
                if (previous != "awaiting_approval") throw Conflict();
                if (w.Revision > 1 && body.Revision == null) throw Invalid("revision");
                if (body.Approved == null || body.Channel is not (null or "presencial" or "whatsapp" or "telefone" or "email"))
                    throw Invalid("approval");
                if (body.Approved.Value)
                {
                    Text(body.ApprovedByName,"approvedByName");
                    await Parts(w,"hold");
                    next = "approved";
                }
                decision = body.Approved.Value ? "approved" : "rejected";
                details = details with { ApprovalStatus = decision, ApprovedAt = DateTime.UtcNow,
                    ApprovedByName = body.ApprovedByName, ApprovalChannel = body.Channel };
                break;
            case "complete":
                if (previous != "in_progress") throw Conflict();
                if (body.Items != null) throw Invalid("items");
                if (body.WarrantyDays is < 0 or > 3650) throw Invalid("warrantyDays");
                details = details with { Solution = body.Solution ?? details.Solution, Diagnosis = body.Diagnosis ?? details.Diagnosis,
                    WarrantyDays = body.WarrantyDays ?? details.WarrantyDays };
                await Parts(w,"sell");
                w.CompletedAt = DateTime.UtcNow;
                w.WarrantyUntil = details.WarrantyDays == 0 ? null : Today.AddDays(details.WarrantyDays);
                next = "completed";
                break;
            case "deliver":
                if (previous != "completed") throw Conflict();
                await Deliver(w,body);
                details = Details(w);
                next = "delivered";
                break;
            case "cancel":
                details = details with { CancelReason = Text(body.Reason ?? body.Notes,"reason") };
                if (w.StockReserved) await Parts(w,"release");
                if (previous == "completed") await Parts(w,"undo");
                w.CancelledAt = DateTime.UtcNow;
                next = "cancelled";
                break;
            default: throw Invalid("action");
        }
        w.Details = Serialize(details);
        RecordStep(w,previous,next,body,hash,quote,decision);
        return Results.Ok(WorkView(w));
    }
}
