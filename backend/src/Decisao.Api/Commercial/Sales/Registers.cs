using Decisao.Domain;
using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed partial class CatalogService
{
    /// <summary>Queries register sessions in the permitted store scope.</summary>
    private IQueryable<CashSession> Registers()
    {
        var all = can("cash_sessions.read_all");
        return Finance<CashSession>().Where(x => stores.Any(s => s.Id == x.StoreId) &&
            (all || x.OperatorId == db.Scope.ActorId));
    }

    /// <summary>Finds the operator's register session in the requested store.</summary>
    private async Task<CashSession?> OwnSession(Guid store) => await Registers().SingleOrDefaultAsync(
        x => x.OperatorId == db.Scope.ActorId && x.StoreId == store && x.Status == "open", Ct);

    /// <summary>Projects the shift and its register amounts for the client.</summary>
    private static object RegisterView(CashSession x, object? methods = null, object? pendingDevices = null) => new
    {
        x.Id, x.StoreId, x.OperatorId, x.FinancialAccountId, x.OpenedAt, x.ClosedAt, x.Status, x.Notes, methods, pendingDevices,
        openingAmount = Money(x.OpeningAmount), supplies = Money(x.Supplies), withdrawals = Money(x.Withdrawals),
        cashSales = Money(x.CashSales), refunds = Money(x.Refunds), expected = Money(x.Expected),
        closingAmountDeclared = x.ClosingAmountDeclared is decimal amount ? Money(amount) : null,
        difference = x.ClosingAmountDeclared is decimal declared ? Money(declared - x.Expected) : null
    };

    /// <summary>Resolves the active shift for this operator.</summary>
    internal async Task<IResult> CurrentShift(Guid storeId)
    {
        Require("cash_sessions.open");
        return Results.Ok(RegisterView(await OwnSession(storeId) ?? throw Missing()));
    }

    /// <summary>Lists register shifts within the requested scope.</summary>
    internal async Task<IResult> Shifts(Guid? id = null)
    {
        if (!can("cash_sessions.read_all")) Require("cash_sessions.open");
        var q = Registers();
        if (id.HasValue)
        {
            var shift = await q.SingleOrDefaultAsync(x => x.Id == id, Ct) ?? throw Missing();
            var data = await Finance<Sale>().Where(x => x.CashSessionId == id && x.Status == "completed")
                .Select(x => x.Payments).ToListAsync(Ct);
            var methods = data.SelectMany(x => Parse<PaidLine>(x)).GroupBy(x => new { x.Payment.PaymentMethodId, x.Kind, x.Name })
                .OrderBy(x => x.Key.Kind).ThenBy(x => x.Key.PaymentMethodId)
                .Select(g => new { g.Key.PaymentMethodId, g.Key.Kind, g.Key.Name, amount = Money(g.Sum(x => x.Payment.Amount)) });
            // Device counts belong to the operator and company, not a particular store or shift.
            var pending = await Devices().Where(x => shift.Status == "open" && shift.OperatorId == db.Scope.ActorId &&
                    x.UserId == shift.OperatorId && x.RevokedAt == null && x.Pending > 0)
                .OrderBy(x => x.Number).Select(x => new { x.Id, x.Number, x.Name, x.Pending, x.LastSeenAt }).ToListAsync(Ct);
            return Results.Ok(RegisterView(shift, methods, pending));
        }
        if (Filter("storeId") is Guid store) q = q.Where(x => x.StoreId == store);
        if (Query("status") is string status) q = q.Where(x => x.Status == status);
        return Results.Ok((await QueryPageAsync(q.OrderByDescending(x => x.Id))).Select(x => RegisterView(x)));
    }

    /// <summary>Opens a register with its initial cash balance.</summary>
    internal async Task<IResult> OpenRegister(OpenShift input)
    {
        Require("cash_sessions.open");
        await Lock();
        Number(input.OpeningAmount, "openingAmount");
        await StoreAccess(input.StoreId);
        var account = await Bank(input.FinancialAccountId);
        if (account.Kind != "cash" || account.StoreId != input.StoreId) throw Invalid("financialAccountId");
        if (await OwnSession(input.StoreId) != null || await Finance<CashSession>().AnyAsync(
            x => x.FinancialAccountId == account.Id && x.Status == "open", Ct)) throw Conflict("cash_session_open");
        if (input.FromAccountId is Guid source)
        {
            Require("financial_transfers.create");
            await PostCash("transfer", new CashInput(FromAccountId: source, ToAccountId: account.Id,
                Amount: input.OpeningAmount, Description: "Abertura de caixa"));
        }
        var shift = Book(new CashSession { OperatorId = db.Scope.ActorId, StoreId = input.StoreId,
            FinancialAccountId = account.Id, OpeningAmount = input.OpeningAmount });
        return Results.Json(RegisterView(shift), statusCode: 201);
    }

    /// <summary>Records a register operation against the selected shift.</summary>
    internal async Task<IResult> MoveRegister(Guid id, string action, ShiftAction body)
    {
        Require(action == "close" ? "cash_sessions.close" : "cash_sessions.open");
        await Lock();
        var shift = await Registers().SingleOrDefaultAsync(x => x.Id == id && x.OperatorId == db.Scope.ActorId, Ct) ?? throw Missing();
        var operation = Child(body.Id ?? Guid.Empty);
        if (action != "close" && body.Id.HasValue)
        {
            var previous = await Finance<CashEntry>().Where(x => x.OperationId == operation).FirstOrDefaultAsync(Ct);
            if (previous != null)
            {
                if (previous.CashSessionId != id || previous.ActorId != db.Scope.ActorId || previous.Kind != "cash_" + action ||
                    previous.Fingerprint != SalesHash(body)) throw Conflict("operation_conflict");
                return Results.Ok(EntryView(previous));
            }
        }
        if (shift.Status != "open") throw Conflict();
        if (action == "close")
        {
            Number(body.ClosingAmountDeclared, "closingAmountDeclared");
            shift.ClosingAmountDeclared = body.ClosingAmountDeclared ?? throw Invalid("closingAmountDeclared");
            shift.Notes = body.Notes;
            shift.ClosedAt = DateTime.UtcNow;
            shift.Status = "closed";
            return Results.Ok(RegisterView(shift));
        }
        var amount = body.Amount ?? 0;
        Number(amount, "amount");
        if (amount <= 0) throw Invalid("amount");
        var supply = action == "supply";
        if (!supply && amount > shift.Expected) throw Conflict("insufficient_cash");
        if (supply) shift.Supplies += amount;
        else shift.Withdrawals += amount;
        var entry = Book(new CashEntry { AccountId = shift.FinancialAccountId, CashSessionId = id, ActorId = db.Scope.ActorId,
            Kind = "cash_" + action, Principal = amount, Delta = supply ? amount : -amount, Date = Today,
            Description = (supply ? "Suprimento" : "Sangria") + (body.Description == null ? "" : ": " + body.Description),
            OperationId = operation, Fingerprint = SalesHash(body) });
        Pair(entry.Id, shift.StoreId, Today, entry.Kind, CashCode(entry.AccountId), "cash_clearing", entry.Delta);
        return Results.Ok(EntryView(entry));
    }
}
