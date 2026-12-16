using Decisao.Api.Infrastructure.Storage;
using Decisao.Api.Common.Http;
using System.Text.RegularExpressions;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Documents;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Sales;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.ServiceOrders;

public sealed class ListServiceOrders : ListEndpoint<ServiceOrderResource, ServiceOrder, ServiceOrderRequest, ServiceOrderResponse>;
public sealed class ExportServiceOrders : ExportEndpoint<ServiceOrderResource, ServiceOrder, ServiceOrderRequest, ServiceOrderResponse>;
public sealed class CountServiceOrders : CountEndpoint<ServiceOrderResource, ServiceOrder, ServiceOrderRequest, ServiceOrderResponse>;
public sealed class ServiceOrderTrash : TrashEndpoint<ServiceOrderResource, ServiceOrder, ServiceOrderRequest, ServiceOrderResponse>;
public sealed class GetServiceOrder : GetEndpoint<ServiceOrderResource, ServiceOrder, ServiceOrderRequest, ServiceOrderResponse>;
public sealed class CreateServiceOrder : CreateEndpoint<ServiceOrderResource, ServiceOrder, ServiceOrderRequest, ServiceOrderResponse>;
public sealed class PutServiceOrder : PutEndpoint<ServiceOrderResource, ServiceOrder, ServiceOrderRequest, ServiceOrderResponse>;
public sealed class DeleteServiceOrder : DeleteEndpoint<ServiceOrderResource, ServiceOrder, ServiceOrderRequest, ServiceOrderResponse>;
public sealed class ServiceOrderRevisions : RevisionsEndpoint<ServiceOrderResource, ServiceOrder, ServiceOrderRequest, ServiceOrderResponse>;
public sealed class RestoreServiceOrder : RestoreEndpoint<ServiceOrderResource, ServiceOrder, ServiceOrderRequest, ServiceOrderResponse>;

/// <summary>An action on a service order the caller can see</summary>
internal static class ServiceOrderActions
{
    public static readonly ServiceOrderResource Resource = new();

    public static Task<ServiceOrderResponse> Run(IEndpoint endpoint, string permission,
        Func<ServiceOrderFlows, ServiceOrder, Task> change, CancellationToken ct) =>
        endpoint.Act(Resource, "service_order", permission,
            (context, order) => change(context.Services.GetRequiredService<ServiceOrderFlows>(), order), ct);
}

/// <summary>PUT /v1/service-orders/{id}/items: the items with the checks of a PUT; the reservation follows</summary>
public sealed class ReplaceServiceItems : Endpoint<ItemsBody, ServiceOrderResponse>
{
    public override void Configure()
    {
        Put("/v1/service-orders/{recordId}/items");
    }

    public override async Task HandleAsync(ItemsBody body, CancellationToken ct) => await Send.OkAsync(await ServiceOrderActions.Run(this,
        "service_orders.update", async (flows, order) =>
        {
            if (!ServiceOrderFlows.Editable.Contains(order.Status))
            {
                throw DocumentNumbers.InvalidStatus(order.Status, "alterar");
            }
            var before = ServiceOrderFlows.Parts(order.Items);
            order.Items.Clear();
            foreach (var row in body.Items!)
            {
                var item = new ServiceOrderItem { Id = Ids.New() };
                ServiceOrderResource.ApplyItem(row, item);
                order.Items.Add(item);
            }
            await flows.Totals(order, body.Items!.Select(i => i.UnitPrice).ToList());
            if (order.StockReserved)
            {
                var stock = HttpContext.RequestServices.GetRequiredService<Stock.StockService>();
                await stock.Release(order.WarehouseId, before);
                await flows.Reserve(order);
            }
        }, ct), ct);
}

/// <summary>PUT /v1/service-orders/{id}/equipments</summary>
public sealed class ReplaceServiceEquipments : Endpoint<EquipmentsBody, ServiceOrderResponse>
{
    public override void Configure()
    {
        Put("/v1/service-orders/{recordId}/equipments");
    }

    public override async Task HandleAsync(EquipmentsBody body, CancellationToken ct) => await Send.OkAsync(await ServiceOrderActions.Run(
        this, "service_orders.update", (_, order) =>
        {
            if (!ServiceOrderFlows.Editable.Contains(order.Status))
            {
                throw DocumentNumbers.InvalidStatus(order.Status, "alterar");
            }
            order.Equipment.Clear();
            foreach (var row in body.Equipments!)
            {
                var equipment = new ServiceOrderEquipment { Id = Ids.New() };
                ServiceOrderResource.ApplyEquipment(row, equipment);
                order.Equipment.Add(equipment);
            }
            return Task.CompletedTask;
        }, ct), ct);
}

/// <summary>POST /v1/service-orders/{id}/assign</summary>
public sealed class AssignServiceOrder : Endpoint<AssignBody, ServiceOrderResponse>
{
    public override void Configure()
    {
        Post("/v1/service-orders/{recordId}/assign");
    }

    public override async Task HandleAsync(AssignBody body, CancellationToken ct) => await Send.OkAsync(await ServiceOrderActions.Run(this,
        "service_orders.assign", async (flows, order) =>
        {
            if (order.Status is "delivered" or "cancelled")
            {
                throw DocumentNumbers.InvalidStatus(order.Status, "atribuir");
            }
            await flows.RequireMember(body.TechnicianId!.Value, "technicianId");
            order.TechnicianId = body.TechnicianId;
        }, ct), ct);
}

/// <summary>
/// POST /v1/service-orders/{id}/status: the transitions of 04 §11.4 that need no data; into
/// in_progress the parts are reserved (and startedAt set the first time); reopening a completed
/// order brings its parts back and needs service_orders.complete
/// </summary>
public sealed class MoveServiceOrder : Endpoint<StatusBody, ServiceOrderResponse>
{
    public override void Configure()
    {
        Post("/v1/service-orders/{recordId}/status");
    }

    public override async Task HandleAsync(StatusBody body, CancellationToken ct)
    {
        var to = body.Status!;
        if (to == "cancelled")
        {
            var reason = string.IsNullOrWhiteSpace(body.Notes) ? "Cancelada" : body.Notes;
            await Send.OkAsync(await ServiceOrderActions.Run(this, "service_orders.cancel", (flows, order) => flows.Cancel(order, reason), ct),
                ct);
            return;
        }
        await Send.OkAsync(await ServiceOrderActions.Run(this, "service_orders.update", async (flows, order) =>
        {
            var from = order.Status;
            if (!ServiceOrderFlows.Transitions(from).Contains(to))
            {
                throw Problem.Conflict("invalid_transition", $"A OS não vai de {from} para {to}.").ToException();
            }
            if (from == "completed")
            {
                (await Resolve<Authenticator>().Caller()).Require("service_orders.complete");
                await flows.ReturnParts(order);
                order.CompletedAt = null;
                order.WarrantyUntil = null;
            }
            if (to == "in_progress")
            {
                order.StartedAt ??= Clock.Now();
                if (!order.StockReserved)
                {
                    await flows.Reserve(order);
                    order.StockReserved = true;
                }
            }
            if (to == "awaiting_approval")
            {
                order.ApprovalStatus = "pending";
            }
            flows.MoveTo(order, to, body.Notes);
        }, ct), ct);
    }
}

/// <summary>POST /v1/service-orders/{id}/approval: the customer's answer to the quote</summary>
public sealed class ApproveServiceOrder : Endpoint<ApprovalBody, ServiceOrderResponse>
{
    public override void Configure()
    {
        Post("/v1/service-orders/{recordId}/approval");
    }

    public override async Task HandleAsync(ApprovalBody body, CancellationToken ct) => await Send.OkAsync(await ServiceOrderActions.Run(this,
        "service_orders.update", (flows, order) =>
        {
            var current = order.Status;
            if (current != "awaiting_approval")
            {
                throw DocumentNumbers.InvalidStatus(current, "aprovar");
            }
            var approved = body.Approved!.Value;
            order.ApprovalStatus = approved ? "approved" : "rejected";
            order.ApprovedAt = Clock.Now();
            order.ApprovedByName = body.ApprovedByName;
            order.ApprovalChannel = body.Channel;
            // Rejected, it stays waiting: it is completed with what was done (the diagnosis fee)
            if (approved)
            {
                flows.MoveTo(order, "approved", "Aprovada por " + (body.ApprovedByName ?? "cliente"));
            }
            else
            {
                flows.History(order, current, current, "Orçamento recusado");
            }
            return Task.CompletedTask;
        }, ct), ct);
}

/// <summary>POST /v1/service-orders/{id}/complete: the parts out of the stock, → completed</summary>
public sealed class CompleteServiceOrder : Endpoint<CompleteBody, ServiceOrderResponse>
{
    public override void Configure()
    {
        Post("/v1/service-orders/{recordId}/complete");
    }

    public override async Task HandleAsync(CompleteBody body, CancellationToken ct) => await Send.OkAsync(await ServiceOrderActions.Run(this,
        "service_orders.complete", async (flows, order) =>
        {
            var current = order.Status;
            if (current != "in_progress" && !(current == "awaiting_approval" && order.ApprovalStatus == "rejected"))
            {
                throw DocumentNumbers.InvalidStatus(current, "concluir");
            }
            if (body.Diagnosis is not null)
            {
                order.Diagnosis = body.Diagnosis;
            }
            if (body.Solution is not null)
            {
                order.Solution = body.Solution;
            }
            if (body.WarrantyDays is { } days)
            {
                order.WarrantyDays = days;
            }
            if (string.IsNullOrWhiteSpace(order.Diagnosis) && string.IsNullOrWhiteSpace(order.Solution))
            {
                throw Problem.Invalid("solution", "Informe o diagnóstico ou a solução.").ToException();
            }
            await flows.Complete(order);
        }, ct), ct);
}

/// <summary>
/// POST /v1/service-orders/{id}/deliver: payments covering the total, or a payment term (one
/// receivable); with signature, the customer's signature (a PNG in base64, or a data URL)
/// </summary>
public sealed partial class DeliverServiceOrder(Images images) : Endpoint<DeliverBody, ServiceOrderResponse>
{
    [GeneratedRegex("^data:image/[a-z]+;base64,")]
    private static partial Regex DataUrl();

    public override void Configure()
    {
        Post("/v1/service-orders/{recordId}/deliver");
    }

    public override async Task HandleAsync(DeliverBody body, CancellationToken ct)
    {
        var payments = (body.Payments ?? []).Select(p => new Payment(p.PaymentMethodId, Math.Round(p.Amount!.Value, 2,
            MidpointRounding.AwayFromZero), p.Installments!.Value, p.ReceivedAmount, p.FirstDueDate)).ToList();
        var caller = await this.Caller("service_orders.complete");
        byte[]? signature = null;
        if (!string.IsNullOrWhiteSpace(body.Signature))
        {
            try
            {
                signature = Convert.FromBase64String(DataUrl().Replace(body.Signature.Trim(), ""));
            }
            catch (FormatException)
            {
                throw Problem.Invalid("signature", "A assinatura deve ser uma imagem PNG em base64.").ToException();
            }
        }
        ServiceOrderResponse? answer = null;
        async Task<string?> Deliver(string? key)
        {
            string? previous = null;
            answer = await ServiceOrderActions.Run(this, "service_orders.complete", async (flows, order) =>
            {
                await flows.Deliver(order, body.PaymentTermId, payments);
                // Kept as they were given (docs/11 §11.1), for the NF-e of the parts
                var ids = (body.Payments ?? []).Select(p => p.PaymentMethodId!.Value).ToList();
                var methods = (await flows.Db.Sql.List<PaymentMethod>($"t.id = any({ids.ToArray()})", ct: ct)).ToDictionary(m => m.Id);
                foreach (var p in body.Payments ?? [])
                {
                    order.Payments.Add(new ServiceOrderPayment
                    {
                        Id = Ids.New(), ServiceOrderId = order.Id, PaymentMethodId = p.PaymentMethodId!.Value,
                        Amount = Math.Round(p.Amount!.Value, 2, MidpointRounding.AwayFromZero), Installments = (short)(p.Installments ?? 1),
                        ReceivedAmount = p.ReceivedAmount, AuthorizationCode = p.AuthorizationCode, CardBrand = p.CardBrand,
                        PixTxid = p.PixTxid, FirstDueDate = p.FirstDueDate, Notes = p.Notes,
                        Method = methods.GetValueOrDefault(p.PaymentMethodId.Value),
                    });
                }
                if (signature is not null)
                {
                    previous = order.CustomerSignaturePath;
                    order.CustomerSignaturePath = key;
                }
            }, ct);
            return previous;
        }
        if (signature is null)
        {
            await Deliver(null);
        }
        else
        {
            var id = Ids.FromPath(HttpContext.Request.RouteValues["recordId"] as string);
            await images.Replace($"{caller.CompanyId}/service-orders/{id}/signature", signature, Deliver, ct);
        }
        await Send.OkAsync(answer!, ct);
    }
}

/// <summary>PUT /v1/service-orders/{id}/signature (multipart: file, kind customer|technician)</summary>
public sealed class SignServiceOrder(Images images) : EndpointWithoutRequest<ServiceOrderResponse>
{
    public override void Configure()
    {
        Put("/v1/service-orders/{recordId}/signature");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await Resolve<Authenticator>().Caller();
        var upload = await Upload.Read(HttpContext.Request, ct);
        var caller = await this.Caller("service_orders.update");
        var kind = upload.Field("kind");
        if (kind is not ("customer" or "technician"))
        {
            throw Problem.Invalid("kind", "Informe customer ou technician.").ToException();
        }
        var id = Ids.FromPath(HttpContext.Request.RouteValues["recordId"] as string);
        ServiceOrderResponse? answer = null;
        await images.Replace($"{caller.CompanyId}/service-orders/{id}/signature", upload.File, async key =>
        {
            string? previous = null;
            answer = await ServiceOrderActions.Run(this, "service_orders.update", (_, order) =>
            {
                if (order.Status == "cancelled")
                {
                    throw DocumentNumbers.InvalidStatus(order.Status, "assinar");
                }
                if (kind == "customer")
                {
                    (previous, order.CustomerSignaturePath) = (order.CustomerSignaturePath, key);
                }
                else
                {
                    (previous, order.TechnicianSignaturePath) = (order.TechnicianSignaturePath, key);
                }
                return Task.CompletedTask;
            }, ct);
            return previous;
        }, ct);
        await Send.OkAsync(answer!, ct);
    }
}

/// <summary>POST /v1/service-orders/{id}/cancel: any status before delivered</summary>
public sealed class CancelServiceOrder : Endpoint<SalesOrders.CancelSaleRequest, ServiceOrderResponse>
{
    public override void Configure()
    {
        Post("/v1/service-orders/{recordId}/cancel");
    }

    public override async Task HandleAsync(SalesOrders.CancelSaleRequest body, CancellationToken ct) =>
        await Send.OkAsync(await ServiceOrderActions.Run(this, "service_orders.cancel", (flows, order) => flows.Cancel(order, body.Reason!),
            ct), ct);
}

/// <summary>GET /v1/service-orders/board: the open orders by status, with the counts</summary>
public sealed class ServiceOrderBoard(AppDbContext db) : EndpointWithoutRequest<List<BoardColumn>>
{
    public override void Configure()
    {
        Get("/v1/service-orders/board");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await this.Caller("service_orders.read");
        var sql = db.Sql;
        var scope = new SqlText("t.tenant_id = ").Value(sql.TenantId);
        ServiceOrderActions.Resource.Scope(caller)?.Invoke(scope);
        var counts = (await sql.Rows(new SqlText("select t.status, count(*) from service_order t where ").Also(x => Crud.Append(x, scope))
            .Push(" group by t.status"), r => (Key: r.GetString(0), Count: r.GetInt64(1)), ct)).ToDictionary(g => g.Key, g => g.Count);
        var columns = new List<BoardColumn>();
        foreach (var status in ServiceOrderFlows.Board)
        {
            var cards = await sql.Rows(new SqlText("select t.id, t.code, t.priority, t.customer_id, t.technician_id, t.promised_at, t.total, p.name"
                    + " from service_order t left join partner p on p.tenant_id = t.tenant_id and p.id = t.customer_id where ")
                    .Also(x => Crud.Append(x, scope)).Append($" and t.status = {status}")
                    .Push(" order by t.promised_at is null, t.promised_at, t.number limit 50"),
                r => new
                {
                    Id = r.GetGuid(0), Code = r.GetString(1), Priority = r.GetString(2), CustomerId = r.GetGuid(3),
                    TechnicianId = r.IsDBNull(4) ? (Guid?)null : r.GetGuid(4), PromisedAt = r.IsDBNull(5) ? (DateTime?)null : r.GetFieldValue<DateTime>(5),
                    Total = r.GetDecimal(6), Name = r.IsDBNull(7) ? null : r.GetString(7),
                }, ct);
            columns.Add(new BoardColumn(status, counts.GetValueOrDefault(status), cards.Select(c => new BoardCard(c.Id, c.Code, c.Priority,
                c.CustomerId, c.Name, c.TechnicianId, c.PromisedAt, ServiceOrderFlows.Overdue(c.PromisedAt, status), c.Total)).ToList()));
        }
        await Send.OkAsync(columns, ct);
    }
}

public sealed record ServiceOrderPrint(Party? Company, StoreParty? Store, Party? Customer, ServiceOrderResponse Order, string TotalInWords,
    ContractTemplates.PrintContract Contract);

/// <summary>GET /v1/service-orders/{id}/print: the data of the printed order (entry and delivery)</summary>
public sealed class PrintServiceOrder(AppDbContext db) : Endpoint<RecordPath, ServiceOrderPrint>
{
    public override void Configure()
    {
        Get("/v1/service-orders/{recordId}/print");
    }

    public override async Task HandleAsync(RecordPath path, CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId("service_orders.read", path.RecordId);
        var order = await Crud.Find(ServiceOrderActions.Resource, db.Sql, caller, id, ct) ?? throw Problem.NotFound().ToException();
        var partner = await db.Sql.Find<Partner>(order.CustomerId, ct);
        // The fields of the contract of provision of services (04 §8.1): the company, the store,
        // the customer and the order
        var values = await ContractTemplates.ContractTemplates.Values(db, order.StoreId, order.CustomerId, ct);
        if (order.ContactPhone is not null && values.GetValueOrDefault("cliente.telefone", "").Length == 0)
        {
            values["cliente.telefone"] = ContractTemplates.ContractTemplates.Phone(order.ContactPhone);
        }
        values["os.numero"] = order.Code;
        values["os.abertura"] = ContractTemplates.ContractTemplates.Moment(order.OpenedAt);
        values["os.previsao"] = ContractTemplates.ContractTemplates.Day(order.PromisedAt);
        values["os.problema"] = order.ReportedIssue;
        values["os.equipamentos"] = string.Join("; ", order.Equipment.OrderBy(e => e.Id).Select(e =>
        {
            var text = string.Join(' ', new[] { e.EquipmentType, e.Brand, e.Model }.Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s!.Trim()));
            var marks = new List<string>();
            if (!string.IsNullOrEmpty(e.SerialNumber))
            {
                marks.Add("série " + e.SerialNumber);
            }
            if (!string.IsNullOrEmpty(e.Imei))
            {
                marks.Add("IMEI " + e.Imei);
            }
            return marks.Count > 0 ? $"{text} ({string.Join(", ", marks)})" : text;
        }));
        values["os.garantia_dias"] = order.WarrantyDays.ToString(System.Globalization.CultureInfo.InvariantCulture);
        values["os.total"] = ContractTemplates.ContractTemplates.Money(order.Total);
        values["os.total_extenso"] = InWords.Of(order.Total);
        var address = values.GetValueOrDefault("cliente.endereco", "");
        var customer = partner is null ? null
            : new Party(partner.Name, partner.Document, partner.Email, order.ContactPhone ?? partner.Phone, address.Length > 0 ? address : null);
        await Send.OkAsync(new ServiceOrderPrint(await Printing.Company(db, caller.CompanyId), await Printing.Store(db, order.StoreId),
            customer, ServiceOrderActions.Resource.Present(order, caller), InWords.Of(order.Total),
            await ContractTemplates.ContractTemplates.Filled(db, ContractTemplates.ContractTemplates.ServiceOrder, values, ct)), ct);
    }
}
