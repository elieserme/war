using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Documents;
using Decisao.Api.Common.Http;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Sales;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.SalesOrders;

public sealed class ListSalesOrders : ListEndpoint<SalesOrderResource, SalesOrder, SalesOrderRequest, SalesOrderResponse>;
public sealed class ExportSalesOrders : ExportEndpoint<SalesOrderResource, SalesOrder, SalesOrderRequest, SalesOrderResponse>;
public sealed class CountSalesOrders : CountEndpoint<SalesOrderResource, SalesOrder, SalesOrderRequest, SalesOrderResponse>;
public sealed class SalesOrderTrash : TrashEndpoint<SalesOrderResource, SalesOrder, SalesOrderRequest, SalesOrderResponse>;
public sealed class GetSalesOrder : GetEndpoint<SalesOrderResource, SalesOrder, SalesOrderRequest, SalesOrderResponse>;
public sealed class CreateSalesOrder : CreateEndpoint<SalesOrderResource, SalesOrder, SalesOrderRequest, SalesOrderResponse>;
public sealed class PutSalesOrder : PutEndpoint<SalesOrderResource, SalesOrder, SalesOrderRequest, SalesOrderResponse>;
public sealed class DeleteSalesOrder : DeleteEndpoint<SalesOrderResource, SalesOrder, SalesOrderRequest, SalesOrderResponse>;
public sealed class SalesOrderRevisions : RevisionsEndpoint<SalesOrderResource, SalesOrder, SalesOrderRequest, SalesOrderResponse>;
public sealed class RestoreSalesOrder : RestoreEndpoint<SalesOrderResource, SalesOrder, SalesOrderRequest, SalesOrderResponse>;

/// <summary>POST /v1/sales-orders/{id}/quote: draft → quote</summary>
public sealed class QuoteSalesOrder : EndpointWithoutRequest<SalesOrderResponse>
{
    private static readonly SalesOrderResource Resource = new();

    public override void Configure()
    {
        Post("/v1/sales-orders/{recordId}/quote");
    }

    public override async Task HandleAsync(CancellationToken ct) => await Send.OkAsync(await this.Act(Resource, "sales_order", "sales.update",
        async (context, order) =>
        {
            if (order.Status != "draft")
            {
                throw DocumentNumbers.InvalidStatus(order.Status, "orçar");
            }
            order.Status = "quote";
            order.ValidUntil ??= Clock.Today().AddDays((await Companies.CompanySettings.Load(context.Db)).QuoteValidityDays);
        }, ct), ct);
}

/// <summary>POST /v1/sales-orders/{id}/confirm: draft or quote → confirmed, reserving the stock</summary>
public sealed class ConfirmSalesOrder : EndpointWithoutRequest<SalesOrderResponse>
{
    private static readonly SalesOrderResource Resource = new();

    public override void Configure()
    {
        Post("/v1/sales-orders/{recordId}/confirm");
    }

    public override async Task HandleAsync(CancellationToken ct) => await Send.OkAsync(await this.Act(Resource, "sales_order", "sales.update",
        async (context, order) =>
        {
            if (order.Status is not ("draft" or "quote"))
            {
                throw DocumentNumbers.InvalidStatus(order.Status, "confirmar");
            }
            SaleFlows.QuoteExpired(order);
            await context.Services.GetRequiredService<SaleFlows>().Reserve(order);
            order.Status = "confirmed";
            order.ConfirmedAt = Clock.Now();
        }, ct), ct);
}

/// <summary>POST /v1/sales-orders/{id}/complete: the payments given replace the sale's; without a body, the sale's are used</summary>
public sealed class CompleteSalesOrder : EndpointWithoutRequest<SalesOrderResponse>
{
    private static readonly SalesOrderResource Resource = new();

    public override void Configure()
    {
        Post("/v1/sales-orders/{recordId}/complete");
    }

    /// <summary>The payments of the body; null when there is no body</summary>
    private async Task<List<SalesOrderPaymentRequest>?> ReadPayments(CancellationToken ct)
    {
        using var reader = new StreamReader(HttpContext.Request.Body);
        var text = (await reader.ReadToEndAsync(ct)).Trim();
        if (text.Length == 0 || text == "null")
        {
            return null;
        }
        CompleteRequest request;
        try
        {
            // Not an object: as a body without payments
            request = JsonNode.Parse(text) is JsonObject body
                ? body.Deserialize<CompleteRequest>(JsonConventions.Options) ?? new CompleteRequest()
                : new CompleteRequest();
        }
        catch (JsonException error)
        {
            throw JsonBodyErrors.Of(error, typeof(CompleteRequest)).ToException();
        }
        var result = await new CompleteValidator().ValidateAsync(request, ct);
        if (!result.IsValid)
        {
            throw Problem.Validation(result.Errors.GroupBy(e => ValidationProblems.FieldName(e.PropertyName))
                .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToList())).ToException();
        }
        return request.Payments;
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await Resolve<Authenticator>().Caller();
        var payments = await ReadPayments(ct);
        await Send.OkAsync(await this.Act(Resource, "sales_order", "sales.complete", async (context, order) =>
        {
            var current = order.Status;
            if (!SalesOrderResource.Editable.Contains(current))
            {
                throw DocumentNumbers.InvalidStatus(current, "concluir");
            }
            if (payments is not null)
            {
                order.Payments.Clear();
                foreach (var row in payments)
                {
                    var payment = new SalesOrderPayment { Id = Ids.New() };
                    SalesOrderResource.ApplyPayment(row, payment);
                    order.Payments.Add(payment);
                }
            }
            await context.Services.GetRequiredService<SaleFlows>().Complete(order, current == "confirmed");
        }, ct), ct);
    }
}

/// <summary>POST /v1/sales-orders/{id}/cancel: → cancelled, undoing the reservation or the completion</summary>
public sealed class CancelSalesOrder : Endpoint<CancelSaleRequest, SalesOrderResponse>
{
    private static readonly SalesOrderResource Resource = new();

    public override void Configure()
    {
        Post("/v1/sales-orders/{recordId}/cancel");
    }

    public override async Task HandleAsync(CancelSaleRequest request, CancellationToken ct) => await Send.OkAsync(await this.Act(Resource,
        "sales_order", "sales.cancel", async (context, order) =>
        {
            var flows = context.Services.GetRequiredService<SaleFlows>();
            switch (order.Status)
            {
                case "draft" or "quote" or "expired":
                    break;
                case "confirmed":
                    await flows.Release(order);
                    break;
                case "completed":
                    await flows.CancelCompleted(order);
                    break;
                default:
                    throw DocumentNumbers.InvalidStatus(order.Status, "cancelar");
            }
            order.Status = "cancelled";
            order.CancelledAt = Clock.Now();
            order.CancelReason = request.Reason!.Trim();
        }, ct), ct);
}

/// <summary>
/// POST /v1/sales-orders/{id}/review: marks as checked a sale made offline that took more stock
/// than there was (12 §4.2): the stock was looked at and adjusted where needed. Again on one
/// already checked, it answers the sale as it is.
/// </summary>
public sealed class ReviewSalesOrder : EndpointWithoutRequest<SalesOrderResponse>
{
    private static readonly SalesOrderResource Resource = new();

    public override void Configure()
    {
        Post("/v1/sales-orders/{recordId}/review");
    }

    public override async Task HandleAsync(CancellationToken ct) => await Send.OkAsync(await this.Act(Resource, "sales_order", "sales.update",
        (_, order) =>
        {
            order.StockReview = false;
            return Task.CompletedTask;
        }, ct), ct);
}

/// <summary>POST /v1/sales-orders/{id}/duplicate: a new draft with the items at the current prices (201)</summary>
public sealed class DuplicateSalesOrder(Writes writes) : Endpoint<RecordPath, SalesOrderResponse>
{
    private static readonly SalesOrderResource Resource = new();

    public override void Configure()
    {
        Post("/v1/sales-orders/{recordId}/duplicate");
    }

    public override async Task HandleAsync(RecordPath path, CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId("sales.create", path.RecordId);
        var context = this.Context(caller);
        var copy = Ids.New();
        await using (var write = await writes.Begin(caller.CompanyId, caller.UserId, ct))
        {
            var o = await Crud.Find(Resource, context.Db, caller, id, ct) ?? throw Problem.NotFound().ToException();
            var request = new SalesOrderRequest
            {
                Channel = o.Channel, CustomerId = o.CustomerId, CustomerName = o.CustomerName, CustomerDocument = o.CustomerDocument,
                StoreId = o.StoreId, WarehouseId = o.WarehouseId, PaymentTermId = o.PaymentTermId, DiscountPercent = o.DiscountPercent,
                GeneralDiscountAmount = o.DiscountPercent > 0 ? null : o.GeneralDiscountAmount, FreightAmount = o.FreightAmount,
                OtherAmount = o.OtherAmount, ShippingAddress = o.ShippingAddress is null ? null : JsonNode.Parse(o.ShippingAddress),
                Notes = o.Notes, InternalNotes = o.InternalNotes,
                Items = o.Items.OrderBy(i => i.Line).Select(i => new SalesOrderItemRequest
                {
                    ProductId = i.ProductId, Quantity = i.Quantity, DiscountPercent = i.DiscountPercent,
                    DiscountAmount = i.DiscountPercent > 0 ? null : i.DiscountAmount, CommissionPercent = i.CommissionPercent, Notes = i.Notes,
                }).ToList(),
                Payments = [],
            };
            await Crud.Insert(Resource, context, request, copy);
            await write.Commit(ct);
        }
        var answer = await Resource.Query(context.Db).AsNoTracking().FirstAsync(e => e.Id == copy, ct);
        HttpContext.Response.Headers.Location = Origin.Base(HttpContext.Request) + "/v1/sales-orders/" + copy;
        await Send.ResponseAsync(Resource.Present(answer, caller), 201, ct);
    }
}

/// <summary>POST /v1/sales-orders/calculate: the cart of the POS, the totals of the sale, nothing saved</summary>
public sealed class CalculateSalesOrder(Writes writes, SaleFlows flows) : Endpoint<SalesOrderRequest, SalesOrderResponse>
{
    private static readonly SalesOrderResource Resource = new();

    public override void Configure()
    {
        Post("/v1/sales-orders/calculate");
    }

    public override async Task HandleAsync(SalesOrderRequest request, CancellationToken ct)
    {
        var caller = await this.Caller("sales.create");
        var order = new SalesOrder { Id = request.Id ?? Guid.Empty };
        await using (await writes.Begin(caller.CompanyId, caller.UserId, ct))
        {
            Resource.Apply(request, order, this.Context(caller));
            await flows.Compute(order, request.Items?.Select(i => i.UnitPrice).ToList() ?? []);
        }
        await Send.OkAsync(Resource.Present(order, caller), ct);
    }
}

public sealed record PrintPayment(string? Method, [property: Scale(2)] decimal Amount, short Installments,
    [property: Scale(2)] decimal? ReceivedAmount);

public sealed record SalePrint(Party? Company, StoreParty? Store, Party Customer, SalesOrderResponse Order, List<PrintPayment> Payments,
    string TotalInWords, ContractTemplates.PrintContract Contract, SalePrintNfce? Nfce);

/// <summary>
/// The authorized NFC-e of the sale (docs/11 §14), for the coupon; Contingency when it was issued
/// in contingência off-line (§14.6: the DANFE says so)
/// </summary>
public sealed record SalePrintNfce(string? Series, string? Number, string? AccessKey, string? QrCode, string? ConsultUrl, string Environment,
    DateTime? AuthorizedAt, bool Contingency);

/// <summary>GET /v1/sales-orders/{id}/print: the data of the printed sale</summary>
public sealed class PrintSalesOrder(AppDbContext db) : Endpoint<RecordPath, SalePrint>
{
    private static readonly SalesOrderResource Resource = new();

    public override void Configure()
    {
        Get("/v1/sales-orders/{recordId}/print");
    }

    public override async Task HandleAsync(RecordPath path, CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId("sales.read", path.RecordId);
        var order = await Crud.Find(Resource, db, caller, id, ct) ?? throw Problem.NotFound().ToException();
        var payments = new List<PrintPayment>();
        foreach (var p in order.Payments.OrderBy(p => p.Id))
        {
            var method = await db.PaymentMethods.Where(m => m.Id == p.PaymentMethodId).Select(m => m.Name).FirstOrDefaultAsync(ct);
            payments.Add(new PrintPayment(method, p.Amount, p.Installments, p.ReceivedAmount));
        }
        // The fields of the contract of sale (04 §8.1): the company, the store, the customer (as on
        // the sale: consumer final without one) and the sale
        var values = await ContractTemplates.ContractTemplates.Values(db, order.StoreId, order.CustomerId, ct);
        if (!string.IsNullOrEmpty(order.CustomerName))
        {
            values["cliente.nome"] = order.CustomerName;
        }
        else if (values.GetValueOrDefault("cliente.nome", "").Length == 0)
        {
            values["cliente.nome"] = "Consumidor final";
        }
        if (!string.IsNullOrEmpty(order.CustomerDocument))
        {
            values["cliente.documento"] = ContractTemplates.ContractTemplates.Document(order.CustomerDocument);
        }
        values["venda.numero"] = order.Code;
        values["venda.data"] = ContractTemplates.ContractTemplates.Day(order.IssueDate);
        values["venda.entrega"] = ContractTemplates.ContractTemplates.Day(order.DeliveryDate);
        values["venda.itens"] = string.Join("; ", order.Items.OrderBy(i => i.Line).ThenBy(i => i.Id).Select(i => string.Join(' ',
            $"{Finance.Ledger.Plain(i.Quantity).Replace('.', ',')} {i.UnitCode} {i.Description}"
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))));
        values["venda.pagamento"] = string.Join("; ", payments.Select(p =>
            ((p.Method ?? "") + (p.Installments > 1 ? $" em {p.Installments}x" : "")).Trim() + ": "
            + ContractTemplates.ContractTemplates.Money(p.Amount)));
        values["venda.total"] = ContractTemplates.ContractTemplates.Money(order.Total);
        values["venda.total_extenso"] = InWords.Of(order.Total);
        // The authorized NFC-e of the sale: its number, the access key, the QR code, the address of
        // the consultation and whether it was issued off-line; null without one
        var nfce = await db.FiscalDocuments.AsNoTracking()
            .Where(d => d.SourceType == "sales_order" && d.SourceId == id && d.Kind == "nfce" && d.Status == "authorized")
            .OrderByDescending(d => d.CreatedAt)
            .Select(d => new SalePrintNfce(d.Series, d.Number, d.AccessKey, d.QrCode, d.ConsultUrl, d.Environment, d.AuthorizedAt,
                d.Contingency != null))
            .FirstOrDefaultAsync(ct);
        await Send.OkAsync(new SalePrint(await Printing.Company(db, caller.CompanyId), await Printing.Store(db, order.StoreId),
            await Printing.Customer(db, order.CustomerId, order.CustomerName, order.CustomerDocument), Resource.Present(order, caller),
            payments, InWords.Of(order.Total),
            await ContractTemplates.ContractTemplates.Filled(db, ContractTemplates.ContractTemplates.Sale, values, ct), nfce), ct);
    }
}
