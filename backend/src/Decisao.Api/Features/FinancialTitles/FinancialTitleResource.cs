using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Documents;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Finance;
using Decisao.Api.Features.PaymentTerms;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.FinancialTitles;

/// <summary>
/// Accounts receivable and payable (04 §10, §11.6): a manual title gives its installments and
/// changes only while open and without settlements; the titles of sales and purchase
/// receipts are made and changed by them
/// </summary>
public sealed class FinancialTitleResource : CrudResource<FinancialTitle, FinancialTitleRequest, FinancialTitleResponse>
{
    public const string EntityName = "FinancialTitle";

    public override string Route => "/v1/financial-titles";
    public override string Entity => EntityName;
    public override string Permission => "financial_titles";
    public override IReadOnlyList<string> Search => ["code", "description", "documentNumber"];

    /// <summary>Titles with an installment due in the dates, or overdue</summary>
    public override IReadOnlyCollection<string> Extra => ["dueFrom", "dueTo", "overdue"];

    protected override IEnumerable<ResourceField<FinancialTitle>> ListFields =>
    [
        ResourceField<FinancialTitle>.Of("number", e => e.Number),
        ResourceField<FinancialTitle>.Of("code", e => e.Code),
        ResourceField<FinancialTitle>.Of("kind", e => e.Kind),
        ResourceField<FinancialTitle>.Of("partnerId", e => e.PartnerId),
        ResourceField<FinancialTitle>.Of("description", e => e.Description),
        ResourceField<FinancialTitle>.Of("categoryId", e => e.CategoryId),
        ResourceField<FinancialTitle>.Of("costCenterId", e => e.CostCenterId),
        ResourceField<FinancialTitle>.Of("storeId", e => e.StoreId),
        ResourceField<FinancialTitle>.Of("issueDate", e => e.IssueDate),
        ResourceField<FinancialTitle>.Of("competenceDate", e => e.CompetenceDate),
        ResourceField<FinancialTitle>.Of("totalAmount", e => e.TotalAmount),
        ResourceField<FinancialTitle>.Of("paidAmount", e => e.PaidAmount),
        ResourceField<FinancialTitle>.Of("status", e => e.Status),
        ResourceField<FinancialTitle>.Of("documentNumber", e => e.DocumentNumber),
        ResourceField<FinancialTitle>.Of("sourceType", e => e.SourceType),
        ResourceField<FinancialTitle>.Of("sourceId", e => e.SourceId),
        ResourceField<FinancialTitle>.Of("notes", e => e.Notes),
        ResourceField<FinancialTitle>.Of("cancelledAt", e => e.CancelledAt),
        ResourceField<FinancialTitle>.Of("cancelReason", e => e.CancelReason),
    ];

    public override IQueryable<FinancialTitle> Query(AppDbContext db) =>
        db.FinancialTitles.Include(t => t.Installments.OrderBy(i => i.InstallmentNumber).ThenBy(i => i.Id));

    public override async Task Load(Sql sql, IReadOnlyList<FinancialTitle> records, CancellationToken ct)
    {
        await sql.Children(records, e => e.Installments, nameof(FinancialInstallment.TitleId), c => c.TitleId, "t.installment_number, t.id", ct);
    }

    public override async Task SaveChildren(Sql sql, FinancialTitle record, FinancialTitle? stored, CancellationToken ct)
    {
        await sql.SaveChildren(stored?.Installments, record.Installments, c => c.TitleId = record.Id, ct);
    }


    private static bool IsOpen(string status) => status is "open" or "partial";

    private static FinancialInstallmentResponse View(FinancialInstallment i, DateOnly today) => new(i.Id, i.InstallmentNumber,
        i.InstallmentsCount, i.DueDate, i.Amount, i.PaidAmount, i.InterestAmount, i.FineAmount, i.DiscountAmount, i.FeeAmount, i.Status,
        i.PaymentMethodId, i.PaidAt, i.BarCode, i.PixCopyPaste, i.Amount - i.PaidAmount, IsOpen(i.Status) && i.DueDate < today);

    /// <summary>The title as answered and as the history keeps it</summary>
    public static FinancialTitleResponse Snap(FinancialTitle e)
    {
        var today = Clock.Today();
        return new FinancialTitleResponse(e.Id, e.Number, e.Code, e.Kind, e.PartnerId, e.Description, e.CategoryId, e.CostCenterId,
            e.StoreId, e.IssueDate, e.CompetenceDate, e.TotalAmount, e.PaidAmount, e.Status, e.DocumentNumber, e.SourceType, e.SourceId,
            e.Notes, e.CancelledAt, e.CancelReason, RecurrenceOf(e),
            e.Installments.OrderBy(i => i.InstallmentNumber).ThenBy(i => i.Id).Select(i => View(i, today)).ToList());
    }

    public override FinancialTitleResponse ToResponse(FinancialTitle e) => Snap(e);

    private static TitleRecurrence? RecurrenceOf(FinancialTitle e) =>
        e.Recurrence is null ? null : JsonConventions.Deserialize<TitleRecurrence>(e.Recurrence);

    /// <summary>The body's repeat of a new manual title, checked</summary>
    private static (string Frequency, int Count)? RepeatOf(FinancialTitleRequest request)
    {
        if (request.Repeat is null)
        {
            return null;
        }
        if (request.Repeat is not JsonObject body)
        {
            throw Problem.Invalid("repeat", "Informe a frequência e a quantidade.").ToException();
        }
        var frequency = body["frequency"] is JsonValue f && f.TryGetValue<string>(out var text) ? text : "";
        if (frequency is not ("weekly" or "monthly" or "yearly"))
        {
            throw Problem.Invalid("repeat.frequency", "Use weekly, monthly ou yearly.").ToException();
        }
        if (body["count"] is not JsonValue c || !c.TryGetValue<decimal>(out var count) || count != decimal.Truncate(count)
            || count < 2 || count > 60)
        {
            throw Problem.Invalid("repeat.count", "Informe de 2 a 60 títulos.").ToException();
        }
        return (frequency, (int)count);
    }

    public override FinancialTitleRequest FromSnapshot(JsonNode data)
    {
        var request = data.Deserialize(JsonConventions.Info<FinancialTitleRequest>())!;
        request.RestoredNumber = (long?)data["number"];
        request.RestoredCode = (string?)data["code"];
        return request;
    }

    public override void Apply(FinancialTitleRequest r, FinancialTitle e, CrudContext context)
    {
        e.Kind = r.Kind!;
        e.PartnerId = r.PartnerId;
        e.Description = r.Description!;
        e.CategoryId = r.CategoryId!.Value;
        e.CostCenterId = r.CostCenterId;
        e.StoreId = r.StoreId;
        e.IssueDate = r.IssueDate ?? Clock.Today();
        e.CompetenceDate = r.CompetenceDate ?? e.IssueDate;
        e.TotalAmount = Ledger.Round(r.TotalAmount!.Value);
        e.DocumentNumber = r.DocumentNumber;
        e.Notes = r.Notes;
        Children.Replace(e.Installments, r.Installments, (row, i) =>
        {
            i.DueDate = row.DueDate!.Value;
            i.Amount = Ledger.Round(row.Amount!.Value);
            i.PaymentMethodId = row.PaymentMethodId;
            i.BarCode = row.BarCode;
            i.PixCopyPaste = row.PixCopyPaste;
        });
    }

    private static ProblemException FromDocument(FinancialTitle title) => Problem.Conflict("source_document",
        $"O título {title.Code} é de um documento ({title.SourceType}): mude o documento.").ToException();

    private static Task<bool> HasSettlements(AppDbContext db, Guid title) =>
        db.Sql.Exists<FinancialInstallment>($"t.title_id = {title} and t.paid_amount > 0");

    public override async Task Validate(CrudContext context, FinancialTitleRequest request, FinancialTitle record,
        FinancialTitle? existing)
    {
        var db = context.Db;
        var ledger = context.Services.GetRequiredService<Ledger>();
        if (existing is not null)
        {
            DocumentNumbers.RequireEditable(existing.Status, "open");
            if (existing.SourceType != "manual")
            {
                throw FromDocument(existing);
            }
        }
        else
        {
            if (request is { RestoredNumber: { } number, RestoredCode: { } code })
            {
                (record.Number, record.Code) = (number, code);
            }
            else
            {
                (record.Number, record.Code) = await DocumentNumbers.Next(db, "financial_title");
            }
            record.Status = "open";
            record.SourceType = "manual";
            record.SourceId = null;
            record.CancelledAt = null;
            record.CancelReason = null;
            record.Recurrence = RepeatOf(request) is { } repeat
                ? JsonConventions.Serialize(new TitleRecurrence(repeat.Frequency, repeat.Count, 1, record.Id))
                : null;
        }
        record.PaidAmount = 0;
        foreach (var row in record.Installments)
        {
            row.PaidAmount = row.InterestAmount = row.FineAmount = row.DiscountAmount = row.FeeAmount = 0;
            row.Status = "open";
            row.PaidAt = null;
        }
        await ledger.RequireCategory(record.CategoryId, record.Kind == "receivable" ? "income" : "expense", "categoryId");
        if (record.PartnerId is { } partner && !await db.Sql.Exists<Domain.Entities.Partner>($"t.id = {partner}"))
        {
            throw Problem.Invalid("partnerId", "Parceiro não encontrado.").ToException();
        }
        if (record.CostCenterId is { } center && !await db.Sql.Exists<Domain.Entities.CostCenter>($"t.id = {center}"))
        {
            throw Problem.Invalid("costCenterId", "Centro de custo não encontrado.").ToException();
        }
        if (record.StoreId is { } store && !await db.Sql.Exists<Domain.Entities.Store>($"t.id = {store}"))
        {
            throw Problem.Invalid("storeId", "Loja não encontrada.").ToException();
        }
        if (existing is not null && await HasSettlements(db, existing.Id))
        {
            throw Problem.Conflict("title_has_settlements", "O título tem baixas: estorne-as antes de alterar.").ToException();
        }
        var first = request.FirstDueDate ?? record.IssueDate;
        if (request.PaymentTermId is { } term)
        {
            var installments = (await db.Sql.Find<PaymentTerm>(term))?.Installments
                ?? throw Problem.Invalid("paymentTermId", "Condição de pagamento não encontrada.").ToException();
            var dues = Ledger.Split(record.TotalAmount, TermInstallment.Of(JsonNode.Parse(installments) as JsonArray), first);
            record.Installments.Clear();
            record.Installments.AddRange(dues.Select(d => Ledger.Installment(d, null)));
        }
        else if (record.Installments.Count == 0)
        {
            record.Installments.Add(Ledger.Installment(new Due(first, record.TotalAmount), null));
        }
        else
        {
            var sum = record.Installments.Sum(i => i.Amount);
            if (sum != record.TotalAmount)
            {
                throw Problem.Invalid("installments", $"A soma das parcelas ({Ledger.Plain(sum)}) deve ser igual ao total.").ToException();
            }
            var sorted = record.Installments.OrderBy(i => i.DueDate).ToList();
            record.Installments.Clear();
            record.Installments.AddRange(sorted);
        }
        Ledger.NumberInstallments(record);
    }

    /// <summary>
    /// Creates the rest of the series of a repeated title: the same title, each with its dates one
    /// more period ahead, numbered from the sequence; each one is a manual title that changes,
    /// cancels and is paid on its own
    /// </summary>
    public override async Task AfterCreate(CrudContext context, FinancialTitle record)
    {
        if (RecurrenceOf(record) is not { Number: 1 } plan)
        {
            return;
        }
        var db = context.Db;
        for (var n = 1; n < plan.Count; n++)
        {
            var (number, code) = await DocumentNumbers.Next(db, "financial_title");
            var next = new FinancialTitle
            {
                Id = Ids.New(), Number = number, Code = code, Kind = record.Kind, PartnerId = record.PartnerId,
                Description = record.Description, CategoryId = record.CategoryId, CostCenterId = record.CostCenterId,
                StoreId = record.StoreId, IssueDate = plan.Shift(record.IssueDate, n),
                CompetenceDate = plan.Shift(record.CompetenceDate, n), TotalAmount = record.TotalAmount, PaidAmount = 0,
                Status = "open", DocumentNumber = record.DocumentNumber, SourceType = "manual", Notes = record.Notes,
                Recurrence = JsonConventions.Serialize(plan with { Number = n + 1 }),
            };
            next.Installments.AddRange(record.Installments.Select(i => new FinancialInstallment
            {
                Id = Ids.New(), InstallmentNumber = i.InstallmentNumber, InstallmentsCount = i.InstallmentsCount,
                DueDate = plan.Shift(i.DueDate, n), Amount = i.Amount, Status = "open", PaymentMethodId = i.PaymentMethodId,
                BarCode = i.BarCode, PixCopyPaste = i.PixCopyPaste,
            }));
            await db.Sql.Insert(next);
            await db.Sql.InsertMany(next.Installments.Select(i => { i.TitleId = next.Id; return i; }).ToList());
            context.Trail.Record(EntityName, next.Id, RevType.Create, Snap(next));
        }
    }

    public override async Task BeforeDelete(CrudContext context, FinancialTitle record)
    {
        if (record.SourceType != "manual")
        {
            throw FromDocument(record);
        }
        DocumentNumbers.RequireEditable(record.Status, "open");
        if (await HasSettlements(context.Db, record.Id))
        {
            throw Problem.Conflict("title_has_settlements", "O título tem baixas: estorne-as antes de excluir.").ToException();
        }
    }

    public override Task FilterList(Sql sql, SqlText where, QueryParams parameters, Caller caller)
    {
        var from = parameters.Date("dueFrom");
        var to = parameters.Date("dueTo");
        var overdue = parameters.Flag("overdue");
        if (from is null && to is null && !overdue)
        {
            return Task.CompletedTask;
        }
        // A title with an installment due in the period (overdue: open and before today)
        where.Push(" and exists (select 1 from financial_installment i where i.tenant_id = t.tenant_id and i.title_id = t.id");
        if (from is { } f)
        {
            where.And($"i.due_date >= {f}");
        }
        if (to is { } u)
        {
            where.And($"i.due_date <= {u}");
        }
        if (overdue)
        {
            where.And($"i.due_date < {Clock.Today()} and i.status in ('open', 'partial')");
        }
        where.Push(")");
        return Task.CompletedTask;
    }
}
