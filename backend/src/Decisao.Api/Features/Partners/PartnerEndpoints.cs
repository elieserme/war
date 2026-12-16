using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.Partners;

public sealed class ListPartners : ListEndpoint<PartnerResource, Partner, PartnerRequest, PartnerResponse>;
public sealed class ExportPartners : ExportEndpoint<PartnerResource, Partner, PartnerRequest, PartnerResponse>;
public sealed class CountPartners : CountEndpoint<PartnerResource, Partner, PartnerRequest, PartnerResponse>;
public sealed class PartnerTrash : TrashEndpoint<PartnerResource, Partner, PartnerRequest, PartnerResponse>;
public sealed class GetPartner : GetEndpoint<PartnerResource, Partner, PartnerRequest, PartnerResponse>;
public sealed class CreatePartner : CreateEndpoint<PartnerResource, Partner, PartnerRequest, PartnerResponse>;
public sealed class PutPartner : PutEndpoint<PartnerResource, Partner, PartnerRequest, PartnerResponse>;
public sealed class DeletePartner : DeleteEndpoint<PartnerResource, Partner, PartnerRequest, PartnerResponse>;
public sealed class PartnerRevisions : RevisionsEndpoint<PartnerResource, Partner, PartnerRequest, PartnerResponse>;
public sealed class RestorePartner : RestoreEndpoint<PartnerResource, Partner, PartnerRequest, PartnerResponse>;

/// <summary>GET /v1/partners/lookup?document=: the partner of a CPF or CNPJ, with or without punctuation</summary>
public sealed class LookupPartner(AppDbContext db) : EndpointWithoutRequest<PartnerResponse>
{
    private static readonly PartnerResource Resource = new();

    public override void Configure()
    {
        Get("/v1/partners/lookup");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await this.Caller(Resource.Action("read"));
        var digits = Texts.Digits(QueryParams.Of(HttpContext.Request).Get("document"))
            ?? throw Problem.Invalid("document", "Informe o documento.").ToException();
        var partner = (await Crud.Read(Resource, db.Sql, db.Sql.From<Domain.Entities.Partner>($"t.document = {digits}").Push(" limit 1"), ct))
            .FirstOrDefault() ?? throw Problem.NotFound().ToException();
        await Send.OkAsync(Resource.ToResponse(partner), ct);
    }
}

/// <summary>
/// GET /v1/partners/{id}/summary: completed sales, confirmed receipts, what is still to
/// receive and pay (and how much of it is overdue), and the service orders not yet delivered
/// </summary>
public sealed class PartnerSummary(AppDbContext db, Authenticator authenticator) : EndpointWithoutRequest<PartnerSummaryResponse>
{
    public override void Configure()
    {
        Get("/v1/partners/{id}/summary");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Caller();
        var id = Ids.FromPath(Route<string>("id", isRequired: false));
        var caller = await this.Caller("partners.read");
        var sql = db.Sql;
        if (!await sql.Exists<Domain.Entities.Partner>($"t.id = {id}", ct))
        {
            throw Problem.NotFound().ToException();
        }
        // Each figure by what the caller reads, in the stores of their membership
        var scope = caller.StoreScope()?.ToArray();
        var tenant = sql.TenantId;
        var sales = new SqlText("from sales_order s where s.tenant_id = ").Value(tenant).Append($" and s.customer_id = {id} and s.status = 'completed'");
        if (!caller.Can("sales.read"))
        {
            sales.Push(" and false");
        }
        else if (!caller.Can("sales.view_all"))
        {
            sales.Append($" and s.seller_id = {caller.UserId}");
        }
        var receipts = new SqlText("from purchase_receipt r where r.tenant_id = ").Value(tenant).Append($" and r.supplier_id = {id} and r.status = 'confirmed'");
        if (!caller.Can("purchase_receipts.read"))
        {
            receipts.Push(" and false");
        }
        var services = new SqlText("from service_order o where o.tenant_id = ").Value(tenant)
            .Append($" and o.customer_id = {id} and o.status not in ('delivered', 'cancelled')");
        if (!caller.Can("service_orders.read"))
        {
            services.Push(" and false");
        }
        else if (!caller.Can("service_orders.view_all"))
        {
            services.Append($" and (o.technician_id = {caller.UserId} or o.attendant_id = {caller.UserId})");
        }
        if (scope is not null)
        {
            sales.Append($" and s.store_id = any({scope})");
            // A receipt has no store of its own: the one of its warehouse
            receipts.Append($" and exists (select 1 from warehouse w where w.tenant_id = r.tenant_id and w.id = r.warehouse_id and w.store_id = any({scope}))");
            services.Append($" and o.store_id = any({scope})");
        }
        var today = Clock.Today();
        var open = new SqlText("from financial_installment i join financial_title t on t.tenant_id = i.tenant_id and t.id = i.title_id where i.tenant_id = ")
            .Value(tenant).Append($" and t.partner_id = {id} and i.status in ('open', 'partial')");
        if (!caller.Can("financial_titles.read"))
        {
            open.Push(" and false");
        }
        var query = new SqlText("select (select coalesce(sum(s.total), 0) ").Also(x => Crud.Append(x, sales))
            .Push("), (select count(*) ").Also(x => Crud.Append(x, sales))
            .Push("), (select max(s.completed_at) ").Also(x => Crud.Append(x, sales))
            .Push("), (select coalesce(sum(r.total), 0) ").Also(x => Crud.Append(x, receipts))
            .Push("), (select count(*) ").Also(x => Crud.Append(x, receipts))
            .Push("), (select array[coalesce(sum(i.amount - i.paid_amount) filter (where t.kind = 'receivable'), 0)"
                + ", coalesce(sum(i.amount - i.paid_amount) filter (where t.kind = 'receivable' and i.due_date < ").Value(today)
            .Push("), 0), coalesce(sum(i.amount - i.paid_amount) filter (where t.kind = 'payable'), 0)] ").Also(x => Crud.Append(x, open))
            .Push("), (select count(*) ").Also(x => Crud.Append(x, services)).Push(")");
        var response = (await sql.Rows(query, r =>
        {
            var due = r.GetFieldValue<decimal[]>(5);
            return new PartnerSummaryResponse(id, r.GetDecimal(0), r.GetInt64(1), r.IsDBNull(2) ? null : r.GetFieldValue<DateTime>(2),
                r.GetDecimal(3), r.GetInt64(4), due[0], due[1], due[2], r.GetInt64(6));
        }, ct))[0];
        await Send.OkAsync(response, ct);
    }
}
