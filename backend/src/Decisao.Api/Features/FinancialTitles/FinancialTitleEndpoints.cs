using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Documents;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Validation;
using Decisao.Api.Features.Finance;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.FinancialTitles;

public sealed class ListFinancialTitles : ListEndpoint<FinancialTitleResource, FinancialTitle, FinancialTitleRequest, FinancialTitleResponse>;
public sealed class ExportFinancialTitles : ExportEndpoint<FinancialTitleResource, FinancialTitle, FinancialTitleRequest, FinancialTitleResponse>;
public sealed class CountFinancialTitles : CountEndpoint<FinancialTitleResource, FinancialTitle, FinancialTitleRequest, FinancialTitleResponse>;
public sealed class FinancialTitleTrash : TrashEndpoint<FinancialTitleResource, FinancialTitle, FinancialTitleRequest, FinancialTitleResponse>;
public sealed class GetFinancialTitle : GetEndpoint<FinancialTitleResource, FinancialTitle, FinancialTitleRequest, FinancialTitleResponse>;
public sealed class CreateFinancialTitle : CreateEndpoint<FinancialTitleResource, FinancialTitle, FinancialTitleRequest, FinancialTitleResponse>;
public sealed class PutFinancialTitle : PutEndpoint<FinancialTitleResource, FinancialTitle, FinancialTitleRequest, FinancialTitleResponse>;
public sealed class DeleteFinancialTitle : DeleteEndpoint<FinancialTitleResource, FinancialTitle, FinancialTitleRequest, FinancialTitleResponse>;
public sealed class FinancialTitleRevisions : RevisionsEndpoint<FinancialTitleResource, FinancialTitle, FinancialTitleRequest, FinancialTitleResponse>;
public sealed class RestoreFinancialTitle : RestoreEndpoint<FinancialTitleResource, FinancialTitle, FinancialTitleRequest, FinancialTitleResponse>;

/// <summary>POST /v1/financial-titles/{id}/cancel: a manual title, only without settlements (reverse them first)</summary>
public sealed class CancelFinancialTitle(AppDbContext db, Writes writes, Ledger ledger) : Endpoint<CancelTitleRequest, FinancialTitleResponse>
{
    private static readonly FinancialTitleResource Resource = new();

    public override void Configure()
    {
        Post("/v1/financial-titles/{recordId}/cancel");
    }

    public override async Task HandleAsync(CancelTitleRequest request, CancellationToken ct)
    {
        var id = Ids.FromPath(Route<string>("recordId", isRequired: false));
        var caller = await this.Caller("financial_titles.cancel");
        await using (var write = await writes.Begin(caller.CompanyId, caller.UserId, ct))
        {
            var title = await ledger.LockTitle(id) ?? throw Problem.NotFound().ToException();
            if (title.Status == "cancelled")
            {
                throw DocumentNumbers.InvalidStatus(title.Status, "cancelar");
            }
            if (title.SourceType != "manual")
            {
                throw Problem.Conflict("source_document",
                    $"O título {title.Code} é de um documento ({title.SourceType}): mude o documento.").ToException();
            }
            var before = Crud.Json(FinancialTitleResource.Snap(title));
            Ledger.Cancel(title, request.Reason!.Trim(), Clock.Now());
            await ledger.Write(new LockedTitle(title, 0, before));
            await write.Commit(ct);
        }
        var answer = await Resource.Query(db).AsNoTracking().FirstAsync(t => t.Id == id, ct);
        await Send.OkAsync(Resource.Present(answer, caller), ct);
    }
}

public sealed class CancelTitleValidator : Validator<CancelTitleRequest>
{
    public CancelTitleValidator()
    {
        RuleFor(r => r.Reason).NotBlank().MaxLength(1000);
    }
}
