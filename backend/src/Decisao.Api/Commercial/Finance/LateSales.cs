using Decisao.Domain;
using Decisao.Domain.Commercial;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed record LateSaleInput(Guid Id, Guid SellerId, SaleInput Sale, DateOnly PostingDate,
    decimal Amount, string Reason, int ExpectedRevision, Guid? CashAccountId = null);

internal sealed partial class FinanceService
{
    /// <summary>Checks whether the proposed posting date falls in a closed period.</summary>
    private Task<bool> IsClosed(DateOnly date)
    {
        var month = new DateOnly(date.Year,date.Month,1);
        return db.Set<PeriodChange>().Where(x => x.Month == month)
            .OrderByDescending(x => x.Revision).Select(x => x.Closed).FirstOrDefaultAsync(Ct);
    }

    /// <summary>Projects the accounting decision for a delayed offline sale.</summary>
    private static object ApprovalView(LateSaleApproval a) => new
    {
        a.Id, a.SaleId, a.StoreId, a.SellerId, a.ReviewerId, a.OriginalDate, a.PostingDate,
        amount = Money(a.Amount), a.Reason, a.Revision, a.ApprovedAt, a.CashAccountId
    };

    /// <summary>Lists late sales and their accounting decisions.</summary>
    internal async Task<IResult> LateSaleHistory(Guid saleId)
    {
        Require("ledger.adjust");
        if (!allStores) throw Problem(403,"forbidden");
        var rows = await db.Set<LateSaleApproval>().Where(x => x.SaleId == saleId)
            .OrderByDescending(x => x.Revision).ToArrayAsync(Ct);
        return Results.Ok(rows.Select(ApprovalView));
    }

    /// <summary>Records permission to post a separate adjustment in an open period.</summary>
    internal async Task<IResult> ApproveLateSale(LateSaleInput input)
    {
        Require("ledger.adjust");
        if (!allStores) throw Problem(403,"forbidden");
        var sale = input.Sale;
        if (!Ids.IsV7(input.Id) || input.SellerId == Guid.Empty || sale?.Id is not Guid id ||
            !Ids.IsV7(id) || !sale.Complete || sale.OfflineAt is not DateTimeOffset sold ||
            sale.SellerId != null && sale.SellerId != input.SellerId) throw Invalid("sale");
        if (string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Trim().Length > 500) throw Invalid("reason");
        Number(input.Amount,"amount");
        if (input.Amount <= 0 || sale.Payments == null || sale.Payments.Any(x => x == null) ||
            sale.Payments.Sum(x => x.Amount) != input.Amount) throw Invalid("amount");
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(sold.UtcDateTime,"America/Sao_Paulo"));
        if (input.PostingDate <= date || input.PostingDate > Today) throw Invalid("postingDate");
        await Lock();
        var approvals = db.Set<LateSaleApproval>();
        var previous = await approvals.SingleOrDefaultAsync(x => x.Id == input.Id,Ct);
        var approval = new LateSaleApproval(Tenant,Company,input.Id,id,sale.StoreId,input.SellerId,db.Scope.ActorId,
            date,input.PostingDate,input.Amount,SalesHash(sale),input.Reason.Trim(),input.ExpectedRevision + 1,
            previous?.ApprovedAt ?? DateTime.UtcNow,input.CashAccountId);
        if (previous != null)
        {
            if (previous != approval) throw Conflict("operation_conflict");
            return Results.Ok(ApprovalView(previous));
        }
        if (!await stores.AnyAsync(x => x.Id == sale.StoreId,Ct)) throw Missing();
        if (await Finance<Sale>().AnyAsync(x => x.Id == id,Ct)) throw Conflict("operation_conflict");
        if (!await IsClosed(date) || await IsClosed(input.PostingDate)) throw Conflict("period_conflict");
        var last = await approvals.Where(x => x.SaleId == id).OrderByDescending(x => x.Revision).FirstOrDefaultAsync(Ct);
        if ((last?.Revision ?? 0) != input.ExpectedRevision) throw Conflict("period_conflict");
        if (input.CashAccountId is Guid cash)
        {
            var bank = await Bank(cash);
            if (bank.Kind != "cash" || bank.StoreId != sale.StoreId || bank.OpeningDate > input.PostingDate)
                throw Invalid("cashAccountId");
        }
        db.Add(approval);
        return Results.Ok(ApprovalView(approval));
    }

    /// <summary>Resolves the posting adjustment without moving the original sale date.</summary>
    internal async Task<LateSaleApproval?> SaleAdjustment(Sale sale)
    {
        if (sale.ServiceOrderId != null) return null;
        var approval = await db.Set<LateSaleApproval>().Where(x => x.SaleId == sale.Id)
            .OrderByDescending(x => x.Revision).FirstOrDefaultAsync(Ct);
        if (approval == null)
        {
            if (sale.OfflineAt != null && await IsClosed(sale.IssueDate)) throw Conflict("period_closed");
            return null;
        }
        if (sale.OfflineAt == null || approval.SellerId != sale.SellerId || approval.StoreId != sale.StoreId ||
            approval.Fingerprint != sale.Fingerprint || approval.Amount != sale.Total || approval.OriginalDate != sale.IssueDate)
            throw Conflict("operation_conflict");
        if (await IsClosed(approval.PostingDate)) throw Conflict("period_closed");
        return approval;
    }
}
