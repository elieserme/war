using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Partners;

public sealed class ListPartners : ListEndpoint<PartnerResource, Partner, PartnerRequest, PartnerResponse>;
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
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await this.Caller(Resource.Action("read"));
        var digits = Texts.Digits(QueryParams.Of(HttpContext.Request).Get("document"))
            ?? throw Problem.Invalid("document", "Informe o documento.").ToException();
        var partner = await Resource.Query(db).AsNoTracking().FirstOrDefaultAsync(p => p.Document == digits, ct)
            ?? throw Problem.NotFound().ToException();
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
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Caller();
        var id = Ids.FromPath(Route<string>("id", isRequired: false));
        await this.Caller("partners.read");
        if (!await db.Partners.AnyAsync(p => p.Id == id, ct))
        {
            throw Problem.NotFound().ToException();
        }
        var sales = db.SalesOrders.Where(s => s.CustomerId == id && s.Status == "completed");
        var receipts = db.PurchaseReceipts.Where(r => r.SupplierId == id && r.Status == "confirmed");
        var today = Clock.Today();
        var open = db.FinancialInstallments.Where(i => i.Status == "open" || i.Status == "partial")
            .Join(db.FinancialTitles.Where(t => t.PartnerId == id), i => i.TitleId, t => t.Id,
                (i, t) => new { t.Kind, i.DueDate, Due = i.Amount - i.PaidAmount });
        var response = new PartnerSummaryResponse(
            id,
            await sales.SumAsync(s => (decimal?)s.Total, ct) ?? 0m,
            await sales.LongCountAsync(ct),
            await sales.MaxAsync(s => s.CompletedAt, ct),
            await receipts.SumAsync(r => (decimal?)r.Total, ct) ?? 0m,
            await receipts.LongCountAsync(ct),
            await open.Where(i => i.Kind == "receivable").SumAsync(i => (decimal?)i.Due, ct) ?? 0m,
            await open.Where(i => i.Kind == "receivable" && i.DueDate < today).SumAsync(i => (decimal?)i.Due, ct) ?? 0m,
            await open.Where(i => i.Kind == "payable").SumAsync(i => (decimal?)i.Due, ct) ?? 0m,
            await db.ServiceOrders.LongCountAsync(o => o.CustomerId == id && o.Status != "delivered" && o.Status != "cancelled", ct));
        await Send.OkAsync(response, ct);
    }
}
