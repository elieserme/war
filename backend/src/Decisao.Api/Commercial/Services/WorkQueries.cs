using System.Text.Json;
using System.Text.RegularExpressions;
using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;
using static Decisao.Infrastructure.StockWire;

namespace Decisao.Api.Commercial;

internal sealed partial class WorkOrderService
{
    /// <summary>Projects work order details according to the caller's access.</summary>
    internal object WorkView(WorkOrder w, bool print = false)
    {
        var d = Details(w);
        var items = Parse<SoldLine>(w.Lines);
        var payments = Parse<PaidLine>(w.Payments);
        var info = d.Info.ToDictionary(x => x.Id);
        var privateView = !print && (can("service_orders.view_all") || w.TechnicianId == db.Scope.ActorId);
        return new
        {
            w.Id, w.Number, code = JobCode(w), w.Revision, w.Status, w.Priority, w.CustomerId, d.CustomerName,
            d.ContactName, d.ContactPhone, w.StoreId, w.WarehouseId, w.TechnicianId, w.AttendantId, d.ServiceLocation,
            d.ServiceAddress, w.OpenedAt, w.PromisedAt, w.StartedAt, w.CompletedAt, w.DeliveredAt, w.CancelledAt,
            d.CancelReason, d.ReportedIssue, d.Diagnosis, d.Solution, internalNotes = privateView ? d.InternalNotes : null,
            d.CustomerNotes, d.ApprovalStatus, d.ApprovedAt, d.ApprovedByName, d.ApprovalChannel, d.WarrantyDays,
            w.WarrantyOf, w.WarrantyUntil, w.PaymentTermId, w.OfflineAt, w.StockReserved, d.SalesOrderId,
            overdue = w.PromisedAt < DateTime.UtcNow && w.Status is not ("delivered" or "cancelled"),
            subtotalProducts = Money(items.Where(x => info[x.Id].Kind == "product").Sum(x => x.Net + x.Share)),
            subtotalServices = Money(items.Where(x => info[x.Id].Kind == "service").Sum(x => x.Net + x.Share)),
            discountAmount = Money(d.DiscountAmount), otherAmount = Money(d.OtherAmount), total = Money(w.Total),
            paidAmount = Money(payments.Sum(x => x.Payment.Amount)), d.Equipments, d.Answers,
            items = items.Select((x,i) => new { x.Id, line = i+1, info[x.Id].Kind, x.Product.ProductId, x.Product.VariantId,
                x.Product.PackageId, description = x.Product.Name, quantity = Qty(x.Product.Quantity), unitPrice = Money(x.Price),
                discountAmount = Money(x.Discount), total = Money(x.Net), unitCost = !print && Costs ? Qty(x.Cost) : null,
                info[x.Id].TechnicianId, stockApplied = x.MovementId != null && w.CancelledAt == null,
                lots = x.Lots.Select(InventoryService.BatchView), info[x.Id].ServiceCode }),
            payments = payments.Select(x => new { x.Id, x.Payment.PaymentMethodId, paymentMethodName = x.Name,
                paymentMethodKind = x.Kind, amount = Money(x.Payment.Amount), x.Payment.Installments,
                receivedAmount = x.Payment.ReceivedAmount is decimal value ? Money(value) : null }),
            history = Parse<WorkEvent>(w.History).Select(e => new { e.Id, serviceOrderId = w.Id, e.FromStatus,
                e.ToStatus, e.ChangedAt, createdAt = e.ChangedAt, e.CreatedBy, e.Revision, e.Decision, e.Signer, e.Channel,
                notes = privateView ? e.Notes : null })
        };
    }

    /// <summary>Builds the service terms from the saved work and equipment details.</summary>
    private static string Contract(WorkOrder w, WorkDetails d)
    {
        var assets = string.Join(", ",d.Equipments.Select(x => string.Join(" ",
            new[] { x.EquipmentType, x.Brand, x.Model, x.LicensePlate }.Where(s => !string.IsNullOrEmpty(s))) +
            (x.SerialNumber == null ? "" : $" (série {x.SerialNumber})")));
        return Regex.Replace(d.ContractBody,@"\{\{([\w.]+)\}\}", m => (m.Groups[1].Value switch
        {
            "cliente.nome" => d.CustomerName, "cliente.email" => d.CustomerEmail, "cliente.documento" => d.CustomerDocument,
            "cliente.telefone" => d.ContactPhone, "os.equipamentos" => assets, "loja.nome" => d.StoreName,
            "os.codigo" => JobCode(w), "os.total" => w.Total.ToString("C2",new System.Globalization.CultureInfo("pt-BR")),
            "os.defeito" => d.ReportedIssue, "os.garantia" => d.WarrantyDays.ToString(), _ => null
        }) ?? "________________");
    }

    /// <summary>Lists orders visible to the current operator or technician.</summary>
    internal async Task<IResult> WorkList(Guid? id = null, bool print = false, bool board = false, Guid? assetId = null)
    {
        Require("service_orders.read");
        if (id.HasValue)
        {
            var w = await Job(id.Value);
            if (!print) return Results.Ok(WorkView(w));
            var d = Details(w);
            var company = await db.Companies.SingleAsync(Ct);
            return Results.Ok(new { order = WorkView(w,true), store = new { name = d.StoreName },
                company = new { name = company.LegalName, company.Document },
                customer = new { name = d.CustomerName, document = d.CustomerDocument, email = d.CustomerEmail, phone = d.ContactPhone },
                contract = new { kind = "service_order", name = d.ContractName, body = Contract(w,d) } });
        }
        var q = Jobs();
        if (assetId.HasValue)
        {
            var visits = Finance<AssetVisit>();
            q = q.Where(w => visits.Any(v => v.WorkOrderId == w.Id && v.AssetId == assetId));
        }
        if (Filter("customerId") is Guid customer) q = q.Where(w => w.CustomerId == customer);
        if (Filter("storeId") is Guid store) q = q.Where(w => w.StoreId == store);
        if (Filter("technicianId") is Guid tech) q = q.Where(w => w.TechnicianId == tech);
        if (Query("priority") is string priority) q = q.Where(w => w.Priority == priority);
        if (board)
        {
            var result = new List<object>();
            foreach (var status in new[] { "open","diagnosing","awaiting_approval","approved","in_progress","awaiting_parts","completed" })
            {
                var group = q.Where(x => x.Status == status);
                var orders = await group.OrderBy(x => x.PromisedAt).ThenBy(x => x.Number).Take(50).ToListAsync(Ct);
                result.Add(new { status, count = await group.CountAsync(Ct), orders = orders.Select(w => new
                {
                    w.Id, code = JobCode(w), w.Priority, w.CustomerId, Details(w).CustomerName, w.TechnicianId,
                    w.PromisedAt, overdue = w.PromisedAt < DateTime.UtcNow, total = Money(w.Total)
                }) });
            }
            return Results.Ok(result);
        }
        if (Query("status") is string state) q = state == "active" ? q.Where(w => w.Status != "delivered" &&
            w.Status != "cancelled") : q.Where(w => w.Status == state);
        return Results.Ok((await QueryPageAsync(q.OrderByDescending(w => w.Number))).Select(w => WorkView(w)));
    }

    /// <summary>Retrieves equipment records for service history lookup.</summary>
    internal async Task<IResult> Assets()
    {
        Require("service_orders.read");
        var orders = Jobs();
        var visits = Finance<AssetVisit>();
        var q = Finance<ServiceAsset>().Where(x => visits.Any(v => v.AssetId == x.Id && orders.Any(w => w.Id == v.WorkOrderId)));
        if (Filter("customerId") is Guid customer) q = q.Where(x => x.CustomerId == customer);
        if (Query("serialNumber") is string serial) q = q.Where(x => x.SerialNumber == serial.ToUpperInvariant());
        if (Query("licensePlate") is string plate) q = q.Where(x => x.LicensePlate == plate.ToUpperInvariant().Replace("-",""));
        return Results.Ok(await QueryPageAsync(q.OrderBy(x => x.Id)));
    }

    /// <summary>Selects service estimates for review.</summary>
    internal async Task<IResult> WorkQuotes(Guid id)
    {
        Require("service_orders.read");
        var w = await Job(id);
        return Results.Ok(Parse<WorkEvent>(w.History).Where(e => e.Quote != null).Select(e =>
        {
            using var doc = JsonDocument.Parse(e.Quote!);
            var root = doc.RootElement;
            return new { e.Revision, e.ChangedAt, total = Money(root.GetProperty("Total").GetDecimal()),
                items = root.GetProperty("Lines").Deserialize<SoldLine[]>()!.Select(x => new { x.Id, x.Product.Name,
                    quantity = Qty(x.Product.Quantity), unitPrice = Money(x.Price), total = Money(x.Net) }) };
        }).ToArray());
    }

    /// <summary>Aggregates service activity by assigned technician.</summary>
    internal async Task<IResult> TechnicianReport()
    {
        Require("service_orders.view_all");
        Require("reports.financial");
        var (start,end) = financeService.Period();
        var q = Jobs().Where(w => w.Status == "delivered" && w.DeliveredAt != null);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
        var first = TimeZoneInfo.ConvertTimeToUtc(start.ToDateTime(TimeOnly.MinValue),zone);
        var last = TimeZoneInfo.ConvertTimeToUtc(end.ToDateTime(TimeOnly.MaxValue),zone);
        var docs = await QueryPageAsync(q.Where(w => w.DeliveredAt >= first && w.DeliveredAt <= last).OrderBy(w => w.Number));
        var ids = docs.Select(w => w.Id).ToArray();
        var paid = await (from t in financeService.Obligations() join i in Finance<Installment>() on t.Id equals i.TitleId
                          where t.ServiceOrderId != null && ids.Contains(t.ServiceOrderId.Value)
                          group i by t.ServiceOrderId into g select new { Id = g.Key, Paid = g.Sum(i => i.Paid) })
            .ToDictionaryAsync(x => x.Id!.Value, x => x.Paid, Ct);
        return Results.Ok(docs.SelectMany(w =>
        {
            var info = Details(w).Info.ToDictionary(i => i.Id);
            return Parse<SoldLine>(w.Lines).GroupBy(x => info[x.Id].TechnicianId ?? w.TechnicianId)
                .Where(g => g.Key != null).Select(g =>
                {
                    var amount = g.Sum(x => Cents(x.Net * x.CommissionPercent / 100));
                    return new { serviceOrderId = w.Id, technicianId = g.Key, accrued = Money(amount),
                        released = Money(w.Total == 0 ? 0 : Cents(amount * paid.GetValueOrDefault(w.Id) / w.Total)) };
                });
        }));
    }
}
