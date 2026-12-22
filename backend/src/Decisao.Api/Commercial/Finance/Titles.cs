using Decisao.Domain;
using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed partial class FinanceService
{
    /// <summary>Records the accounting recognition of an obligation.</summary>
    internal async Task<FinanceTitle> Recognize(FinanceTitle title)
    {
        title.Number = 1 + (await Finance<FinanceTitle>().MaxAsync(x => (long?)x.Number, Ct) ?? 0);
        Book(title);
        TitlePair(title, false);
        return title;
    }

    /// <summary>Builds the accounting counterpart for a title or its reversal.</summary>
    private void TitlePair(FinanceTitle t, bool reverse)
    {
        var income = t.Kind == "receivable";
        Pair(t.Id, t.StoreId, reverse ? Today : t.CompetenceDate, reverse ? "cancel" : "recognition",
            income ? "receivable" : t.ReceiptId != null ? "inventory" : "expense",
            income ? "income" : "payable", reverse ? -t.TotalAmount : t.TotalAmount);
    }

    /// <summary>Creates the supplier obligation associated with a purchase.</summary>
    internal async Task PurchaseTitle(Purchase d, DateOnly date)
    {
        await Dimensions("expense", d.FinancialCategoryId, null);
        await Recognize(new FinanceTitle { Id = d.Id, ReceiptId = d.Id, PartnerId = d.SupplierId, StoreId = d.StoreId,
            CategoryId = d.FinancialCategoryId, IssueDate = date, CompetenceDate = date, Kind = "payable",
            TotalAmount = d.Total, DocumentNumber = d.InvoiceNumber,
            Description = "Compra " + PurchasingService.PurchaseCode(d) + (d.InvoiceNumber == null ? "" : $" (NF {d.InvoiceNumber})") });
    }

    /// <summary>Cancels or credits existing installments while retaining their history.</summary>
    internal async Task ReleaseTitle(FinanceTitle title, bool returned, string? reason)
    {
        var parts = await Finance<Installment>().Where(x => x.TitleId == title.Id).ToListAsync(Ct);
        if (parts.Any(x => x.Paid > 0)) throw Conflict("title_has_settlements");
        if (title.Status != "open") throw Conflict();
        foreach (var part in parts)
            if (returned) part.Credited = part.Amount;
            else part.Cancelled = true;
        title.Status = returned ? "credited" : "cancelled";
        title.CancelReason = reason;
        TitlePair(title, true);
    }

    /// <summary>Validates cancellation of a financial obligation and reverses its effect.</summary>
    internal async Task<IResult> CancelTitle(Guid id, FinanceAction input)
    {
        Require("financial_titles.cancel");
        await Lock();
        var t = await Obligations().SingleOrDefaultAsync(x => x.Id == id, Ct) ?? throw Missing();
        if (t.ReceiptId != null || t.SaleId != null) throw Conflict("source_document");
        await ReleaseTitle(t, false, Text(input.Reason, "reason"));
        return Results.Ok(TitleView(t, db.Set<Installment>().Local.Where(x => x.TitleId == id).ToArray()));
    }

    /// <summary>Creates the title and its installment schedule.</summary>
    internal async Task<IResult> NewTitle(TitleInput input)
    {
        Require("financial_titles.create");
        await Lock();
        await StoreAccess(input.StoreId);
        if (input.Kind is not ("payable" or "receivable")) throw Invalid("kind");
        if (input.Repeat != null) throw Invalid("repeat");
        Number(input.TotalAmount, "totalAmount");
        if (input.TotalAmount <= 0) throw Invalid("totalAmount");
        await Reference<Partner>(input.PartnerId, "partnerId");
        await Dimensions(input.Kind == "receivable" ? "income" : "expense", input.CategoryId, input.CostCenterId);
        var issue = input.IssueDate ?? Today;
        var title = await Recognize(new FinanceTitle { Id = Child(input.Id ?? Guid.Empty), StoreId = input.StoreId,
            PartnerId = input.PartnerId, Kind = input.Kind, CategoryId = input.CategoryId, CostCenterId = input.CostCenterId,
            IssueDate = issue, CompetenceDate = input.CompetenceDate ?? issue, TotalAmount = input.TotalAmount,
            Description = Text(input.Description, "description"), DocumentNumber = input.DocumentNumber, Notes = input.Notes });
        var schedule = input.Installments;
        if (schedule == null)
        {
            var term = input.PaymentTermId is Guid termId ? await Find<PaymentTerm>(termId) : null;
            if (term is { Active: false }) throw Invalid("paymentTermId");
            var parts = term?.Installments ?? [new TermPart(0, 100)];
            var amounts = Shares(input.TotalAmount, parts.Select(x => x.Percent).ToArray());
            var start = input.FirstDueDate ?? issue;
            int offset = input.FirstDueDate == null ? 0 : parts[0].Days;
            if (start.DayNumber + parts[^1].Days - offset > DateOnly.MaxValue.DayNumber) throw Invalid("firstDueDate");
            schedule = parts.Select((p,i) => new Due(start.AddDays(p.Days - offset), amounts[i])).ToArray();
        }
        else if (input.PaymentTermId != null) throw Invalid("paymentTermId");
        if (schedule.Length is 0 or > 120 || schedule.Any(x => x == null || x.Amount <= 0 ||
            x.Amount > title.TotalAmount || x.DueDate == default) || schedule.Sum(x => x.Amount) != title.TotalAmount)
            throw Invalid("installments");
        var rows = new List<Installment>();
        foreach (var due in schedule.OrderBy(x => x.DueDate))
        {
            Number(due.Amount, "amount");
            await Reference<PaymentMethod>(due.PaymentMethodId, "paymentMethodId");
            var id = Child(due.Id ?? Guid.Empty);
            if (rows.Any(x => x.Id == id)) throw Invalid("id");
            rows.Add(Book(new Installment { Id = id, TitleId = title.Id, Number = rows.Count + 1,
                Amount = due.Amount, DueDate = due.DueDate, PaymentMethodId = due.PaymentMethodId }));
        }
        return Results.Json(TitleView(title, rows.ToArray()), statusCode: 201);
    }

    /// <summary>Derives the display reference for a financial title.</summary>
    private static string TitleCode(FinanceTitle t) => $"TIT-{t.Number:D6}";
    /// <summary>Projects paid, credited and remaining amounts for one installment.</summary>
    private static object PartView(Installment x, FinanceTitle t, int count) => new
    {
        x.Id, x.TitleId, titleCode = TitleCode(t), sourceId = t.ServiceOrderId ?? t.SaleId ?? t.ReceiptId, sourceType = t.ServiceOrderId != null ? "service_order" : t.SaleId != null ? "sales_order" : t.ReceiptId == null ? "manual" : "purchase_receipt",
        t.Kind, t.Description, t.StoreId, t.PartnerId, t.CategoryId, t.CostCenterId, x.PaymentMethodId,
        x.Number, installmentNumber = x.Number, installmentsCount = count, x.DueDate, amount = Money(x.Amount),
        paidAmount = Money(x.Paid), creditedAmount = Money(x.Credited), openAmount = Money(x.Remaining),
        remaining = Money(x.Remaining), overdue = x.DueDate < Today && x.Remaining > 0,
        status = x.Cancelled ? "cancelled" : x.Credited > 0 ? "credited" : x.Remaining == 0 ? "paid" : x.Paid > 0 ? "partial" : "open"
    };
    /// <summary>Combines a title with its payment schedule for the client.</summary>
    private static object TitleView(FinanceTitle t, Installment[] parts) => new
    {
        t.Id, t.Number, code = TitleCode(t), t.Kind, t.Description, t.Status, t.StoreId, t.PartnerId, t.CategoryId, t.CostCenterId,
        t.DocumentNumber, t.Notes, t.IssueDate, t.CompetenceDate, t.CancelReason, sourceId = t.ServiceOrderId ?? t.SaleId ?? t.ReceiptId,
        sourceType = t.ServiceOrderId != null ? "service_order" : t.SaleId != null ? "sales_order" : t.ReceiptId == null ? "manual" : "purchase_receipt", totalAmount = Money(t.TotalAmount),
        paidAmount = Money(parts.Sum(x => x.Paid)), remaining = Money(parts.Sum(x => x.Remaining)),
        installments = parts.OrderBy(x => x.Number).Select(x => PartView(x, t, parts.Length))
    };

    /// <summary>Parses an optional finance date filter.</summary>
    internal DateOnly? FinanceDate(string key) => Query(key) is not string raw ? null :
        DateOnly.TryParseExact(raw, "yyyy-MM-dd", out var value) ? value : throw Problem(400, "bad_request");

    /// <summary>Restricts titles to the requested sources and finance scope.</summary>
    private IQueryable<FinanceTitle> TitleQuery(Guid? id)
    {
        Require("financial_titles.read");
        var q = Obligations();
        if (id != null) q = q.Where(x => x.Id == id);
        if (Filter("storeId") is Guid store) q = q.Where(x => x.StoreId == store);
        if (Filter("partnerId") is Guid partner) q = q.Where(x => x.PartnerId == partner);
        if (Filter("sourceId") is Guid source) q = q.Where(x => x.ServiceOrderId == source || x.ReceiptId == source || x.SaleId == source);
        if (Query("kind") is string kind) q = q.Where(x => x.Kind == kind);
        if (Query("sourceType") is string type) q = q.Where(x => (x.ServiceOrderId != null ? "service_order" : x.SaleId != null ? "sales_order" : x.ReceiptId == null ? "manual" : "purchase_receipt") == type);
        return q;
    }

    /// <summary>Applies due-date and overdue filters before pagination.</summary>
    private IQueryable<Installment> DueQuery()
    {
        var q = Finance<Installment>();
        if (FinanceDate("dueFrom") is DateOnly start) q = q.Where(x => x.DueDate >= start);
        if (FinanceDate("dueTo") is DateOnly end) q = q.Where(x => x.DueDate <= end);
        var now = Today;
        if (Query("overdue") == "true") q = q.Where(x => x.DueDate < now && !x.Cancelled && x.Amount > x.Paid + x.Credited);
        return q;
    }

    /// <summary>Lists the matching financial obligations.</summary>
    internal async Task<IResult> Titles(Guid? id = null)
    {
        var due = DueQuery();
        var q = TitleQuery(id).Where(t => due.Any(p => p.TitleId == t.Id));
        if (Query("status") is string status) q = q.Where(x => x.Status == status);
        var docs = id == null ? await QueryPageAsync(q.OrderByDescending(t => t.Number)) : await q.ToArrayAsync(Ct);
        var ids = docs.Select(x => x.Id).ToArray();
        var parts = (await Finance<Installment>().Where(x => ids.Contains(x.TitleId)).ToListAsync(Ct)).ToLookup(x => x.TitleId);
        var result = docs.Select(t => TitleView(t, parts[t.Id].ToArray()));
        return Results.Ok(id == null ? result : result.SingleOrDefault() ?? throw Missing());
    }

    /// <summary>Combines visible titles and installments with their settlement status.</summary>
    internal async Task<IResult> Installments()
    {
        var titles = TitleQuery(Filter("titleId"));
        var parts = Finance<Installment>();
        var due = DueQuery();
        var statuses = http.Request.Query["status"].SelectMany(s => (s ?? "").Split(',')).Distinct().ToArray();
        if (statuses.Any(s => s is not ("open" or "partial" or "paid" or "credited" or "cancelled")))
            throw Problem(400, "bad_request");
        if (statuses.Length > 0)
            due = due.Where(p => statuses.Contains(p.Cancelled ? "cancelled" : p.Credited > 0 ? "credited" :
                p.Amount == p.Paid + p.Credited ? "paid" : p.Paid > 0 ? "partial" : "open"));
        var q = from p in due join t in titles on p.TitleId equals t.Id
                orderby p.DueDate, p.Id select new { p, t, count = parts.Count(x => x.TitleId == p.TitleId) };
        return Results.Ok((await QueryPageAsync(q)).Select(x => PartView(x.p, x.t, x.count)));
    }
}
