using System.Text.Json.Nodes;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Finance;
using Decisao.Api.Features.FinancialTitles;
using Decisao.Api.Features.PaymentTerms;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Sales;

/// <summary>What is charged: the document (sourceType, sourceId, label as "Venda PV-000001")</summary>
public sealed record Charge(string SourceType, Guid SourceId, string Label, Guid? Customer, Guid Store, DateOnly IssueDate,
    Guid? PaymentTerm, decimal Total, string CategoryCode);

/// <summary>A payment of the document</summary>
public sealed record Payment(Guid? Method, decimal Amount, int Installments, decimal? Received, DateOnly? FirstDueDate);

/// <summary>The open cash session a document joins</summary>
public sealed record CashSessionRef(Guid Id, Guid FinancialAccountId);

/// <summary>The checked payments: their methods, the change and the cash session they join</summary>
public sealed record Checked(List<PaymentMethod> Methods, decimal Change, CashSessionRef? Session);

/// <summary>
/// The money of a sale or a service order (04 §11.3): the payments must add up to the total
/// (cash may give change); cash needs the operator's open cash session in the store. Each
/// payment becomes a receivable of the document: open (store credit, bank slip) or settled at
/// once in the account of its method (cash in the session's), less the fee.
/// </summary>
public sealed class Charges(AppDbContext db, Ledger ledger)
{
    /// <summary>Until the company settings exist (02 §11)</summary>
    public const bool RequireCashSession = true;

    public async Task<Checked> CheckPayments(Charge charge, IReadOnlyList<Payment> payments)
    {
        var methods = new List<PaymentMethod>();
        decimal paid = 0, change = 0;
        for (var i = 0; i < payments.Count; i++)
        {
            var field = $"payments[{i}].";
            var payment = payments[i];
            var method = payment.Method is { } id ? await db.PaymentMethods.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id) : null;
            if (method is not { Active: true })
            {
                throw Problem.Invalid(field + "paymentMethodId", "Forma de pagamento não encontrada ou inativa.").ToException();
            }
            if (payment.Installments > method.MaxInstallments)
            {
                throw Problem.Invalid(field + "installments", $"{method.Name} aceita até {method.MaxInstallments} parcelas.").ToException();
            }
            if (method.GeneratesReceivable && charge.Customer is null)
            {
                throw Problem.Invalid("customerId", method.Name + " exige o cliente.").ToException();
            }
            if (payment.Received is { } received)
            {
                if (!method.AllowsChange)
                {
                    throw Problem.Invalid(field + "receivedAmount", method.Name + " não dá troco.").ToException();
                }
                if (received < payment.Amount)
                {
                    throw Problem.Invalid(field + "receivedAmount", "O valor recebido é menor que o pagamento.").ToException();
                }
                change += received - payment.Amount;
            }
            paid += payment.Amount;
            methods.Add(method);
        }
        if (paid != charge.Total)
        {
            throw Problem.Invalid("payments",
                $"A soma dos pagamentos ({Ledger.Plain(paid)}) deve ser igual ao total ({Ledger.Plain(charge.Total)}).").ToException();
        }
        // The document joins the operator's open session; its cash goes to the session's account
        var cash = methods.Any(m => m.Kind == "cash");
        var session = cash && RequireCashSession ? await OpenSession(charge.Store) : await FindSession(charge.Store);
        return new Checked(methods, Ledger.Round(change), session);
    }

    /// <summary>The open cash session of the user in the store (409 cash_session_required)</summary>
    public async Task<CashSessionRef> OpenSession(Guid store) => await FindSession(store)
        ?? throw Problem.Conflict("cash_session_required", "Abra o caixa nesta loja para receber em dinheiro.").ToException();

    public async Task<CashSessionRef?> FindSession(Guid store)
    {
        var actor = db.Tenant.ActorId ?? Guid.Empty;
        // Shared: the session is not closed while a document takes its money
        var found = await db.CashSessions.FromSql($"""
            select * from cash_session where tenant_id = {db.CurrentTenantId} and operator_id = {actor} and store_id = {store}
            and status = 'open' for share
            """).AsNoTracking().Select(s => new { s.Id, s.FinancialAccountId }).FirstOrDefaultAsync();
        return found is null ? null : new CashSessionRef(found.Id, found.FinancialAccountId);
    }

    private async Task<Guid> Category(Charge charge, string field) => await ledger.CategoryByCode(charge.CategoryCode)
        ?? throw Problem.Invalid(field, $"O plano de contas não tem a categoria {charge.CategoryCode}.").ToException();

    private static NewTitle Title(Charge charge, string description, Guid category, IReadOnlyList<Due> dues, Guid? method) =>
        new("receivable", charge.Customer, description, category, charge.Store, charge.SourceType, charge.SourceId, dues, method, null);

    public async Task Collect(Charge charge, IReadOnlyList<Payment> payments, Checked check)
    {
        for (var i = 0; i < payments.Count; i++)
        {
            await CollectOne(charge, payments[i], check.Methods[i], check.Session, $"payments[{i}].");
        }
    }

    private async Task<List<TermInstallment>?> TermOf(Guid term) =>
        await db.PaymentTerms.Where(t => t.Id == term).Select(t => t.Installments).FirstOrDefaultAsync() is { } installments
            ? TermInstallment.Of(JsonNode.Parse(installments) as JsonArray)
            : null;

    /// <summary>Without payments, one receivable of the total by the term from the issue date</summary>
    public async Task Receivable(Charge charge)
    {
        if (charge.Customer is null)
        {
            throw Problem.Invalid("customerId", "A conta a receber exige o cliente.").ToException();
        }
        var category = await Category(charge, "paymentTermId");
        var terms = charge.PaymentTerm is { } term ? await TermOf(term) : null;
        var dues = Ledger.Split(charge.Total, terms ?? [], charge.IssueDate);
        await ledger.CreateTitle(Title(charge, charge.Label, category, dues, null));
    }

    private async Task CollectOne(Charge charge, Payment payment, PaymentMethod method, CashSessionRef? session, string field)
    {
        var category = await Category(charge, field + "paymentMethodId");
        var description = $"{charge.Label} ({method.Name})";
        var today = Clock.Today();
        var amount = payment.Amount;
        if (method.GeneratesReceivable)
        {
            var first = payment.FirstDueDate ?? today.AddDays(30);
            var terms = charge.PaymentTerm is { } term && payment.Installments == 1 ? await TermOf(term) : null;
            var dues = terms is not null
                ? Ledger.Split(amount, terms, charge.IssueDate)
                : Ledger.SplitMonthly(amount, Math.Max(payment.Installments, 1), first);
            await ledger.CreateTitle(Title(charge, description, category, dues, method.Id));
            return;
        }
        var inSession = method.Kind == "cash" ? session : null;
        var account = inSession?.FinancialAccountId ?? method.FinancialAccountId
            ?? throw Problem.Invalid(field + "paymentMethodId",
                $"{method.Name} não tem conta financeira: informe-a na forma de pagamento.").ToException();
        var due = new Due(today.AddDays(Math.Max(method.DaysToSettle, 0)), amount);
        var title = await ledger.CreateTitle(Title(charge, description, category, [due], method.Id));
        var locked = new LockedTitle(title, 0, Crud.Json(FinancialTitleResource.Snap(title)));
        await ledger.Settle(locked, new Settlement(account, method.Id, inSession?.Id, today, null, null, null, null), field);
        if (method.FeePercent > 0)
        {
            var fee = Ledger.Round(amount * method.FeePercent / 100);
            if (fee > 0)
            {
                var t = Ledger.NewTransaction(account, Ledger.Debit, fee, "fee", $"Taxa {method.Name} — {charge.Label}");
                t.CategoryId = await ledger.CategoryByCode(Ledger.CardFeesCategory);
                t.InstallmentId = locked.Row.Id;
                await ledger.Post(t);
                locked.Row.FeeAmount = fee;
            }
        }
        await ledger.Write(locked);
    }

    /// <summary>
    /// Undoes the money of the document: the settlements and fees made at once are reversed and
    /// the titles cancelled. A receivable already (partly) paid stops it (409): reverse its
    /// settlements first.
    /// </summary>
    public async Task Undo(string sourceType, Guid sourceId, string reason)
    {
        var titles = await db.FinancialTitles.Where(t => t.SourceType == sourceType && t.SourceId == sourceId)
            .OrderBy(t => t.Number).Select(t => t.Id).ToListAsync();
        foreach (var id in titles)
        {
            var title = await ledger.LockTitle(id);
            if (title is null)
            {
                continue;
            }
            foreach (var row in title.Installments.ToList())
            {
                var method = row.PaymentMethodId is { } m ? await db.PaymentMethods.AsNoTracking().FirstOrDefaultAsync(p => p.Id == m) : null;
                var transactions = await db.FinancialTransactions.FromSql($"""
                    select * from financial_transaction where tenant_id = {db.CurrentTenantId} and installment_id = {row.Id}
                    and reversed_at is null and kind in ('settlement', 'fee') order by id for update
                    """).ToListAsync();
                if ((method is null || method.GeneratesReceivable) && transactions.Count > 0)
                {
                    throw Problem.Conflict("title_has_settlements", $"O título {title.Code} já tem baixas: estorne-as antes de cancelar.")
                        .ToException();
                }
                foreach (var t in transactions.OrderBy(t => t.Id))
                {
                    await ledger.Reverse(t, reason);
                }
            }
            // As the reversals left it
            var before = Crud.Json(FinancialTitleResource.Snap(title));
            Ledger.Cancel(title, reason, Clock.Now());
            await ledger.Write(new LockedTitle(title, 0, before));
        }
    }
}
