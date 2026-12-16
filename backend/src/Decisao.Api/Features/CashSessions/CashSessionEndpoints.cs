using System.Text.Json;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Finance;
using Decisao.Api.Features.FinancialTransactions;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.CashSessions;

/// <summary>
/// Cash sessions (04 §8, §11.6): an operator opens one per store in a cash account; the cash
/// sales, withdrawals and supplies move it; closing compares the amount counted with the
/// expected one and posts the difference. Without cash_sessions.read_all an operator only
/// sees their own sessions.
/// </summary>
public static class CashSessions
{
    public const string ReadAll = "cash_sessions.read_all";

    /// <summary>The sessions of the stores of the caller: their own, or all with cash_sessions.read_all</summary>
    /// <summary>A suspended member reads no session</summary>
    public static void Active(Caller caller)
    {
        if (!caller.Access.Active)
        {
            throw Decisao.Api.Features.Auth.Shared.AuthProblems.Inactive();
        }
    }

    public static SqlText Seen(AppDbContext db, Caller caller, Guid id)
    {
        var query = db.Sql.From<CashSession>($"t.id = {id}");
        if (!caller.Can(ReadAll))
        {
            query.Append($" and t.operator_id = {caller.UserId}");
        }
        if (caller.StoreScope() is { } stores)
        {
            query.Append($" and t.store_id = any({stores.ToArray()})");
        }
        return query;
    }

    /// <summary>The session, 404 when it is another operator's and the caller cannot see them all</summary>
    public static async Task<CashSession> Find(AppDbContext db, Caller caller, Guid id, CancellationToken ct) =>
        (await db.Sql.List<CashSession>(Seen(db, caller, id), ct)).FirstOrDefault() ?? throw Problem.NotFound().ToException();

    /// <summary>The user's own open session, locked (the operator closes their cash; read_all may close any)</summary>
    public static async Task<CashSession> LockOwnOpen(AppDbContext db, Caller caller, Guid id)
    {
        await Locks.Row(db, "cash_session", id);
        var session = (await db.Sql.List<CashSession>(Seen(db, caller, id))).FirstOrDefault() ?? throw Problem.NotFound().ToException();
        if (session.Status != "open")
        {
            throw Problem.Conflict("invalid_status", "O caixa já está fechado.").ToException();
        }
        return session;
    }

    /// <summary>
    /// expected = opening + cash sales + supplies − withdrawals (04 §11.6): the cash sales are
    /// posted net of the change, and their reversals count against them
    /// </summary>
    public static async Task<CashSummary> SummaryOf(AppDbContext db, CashSession session)
    {
        var entries = await db.Sql.Rows($"""
            select kind, direction, amount from financial_transaction where tenant_id = {db.CurrentTenantId} and cash_session_id = {session.Id}
            and account_id = {session.FinancialAccountId} and kind <> 'cash_opening'
            """, r => (Kind: r.GetString(0), Direction: r.GetString(1), Amount: r.GetDecimal(2)));
        decimal sales = 0, supplies = 0, withdrawals = 0;
        foreach (var t in entries)
        {
            switch (t.Kind)
            {
                case "cash_supply":
                    supplies += t.Amount;
                    break;
                case "cash_withdrawal":
                    withdrawals += t.Amount;
                    break;
                case "settlement" or "reversal":
                    sales += t.Direction == Ledger.Credit ? t.Amount : -t.Amount;
                    break;
            }
        }
        var methods = await db.Sql.Rows($"""
            select m.id, m.name, m.kind, sum(p.amount) from sales_order o
            join sales_order_payment p on p.tenant_id = o.tenant_id and p.sales_order_id = o.id
            join payment_method m on m.tenant_id = p.tenant_id and m.id = p.payment_method_id
            where o.tenant_id = {db.CurrentTenantId} and o.cash_session_id = {session.Id} and o.status = 'completed'
            group by m.id, m.name, m.kind, m.sort_order order by m.sort_order, m.name
            """, r => (Id: r.GetGuid(0), Name: r.GetString(1), Kind: r.GetString(2), Amount: r.GetDecimal(3)));
        var expected = Ledger.Round(session.OpeningAmount + sales + supplies - withdrawals);
        return new CashSummary(session.Id, session.Status, session.OpeningAmount, Ledger.Round(sales), Ledger.Round(supplies),
            Ledger.Round(withdrawals), expected, methods.Select(m => new MethodTotal(m.Id, m.Name, m.Kind, Ledger.Round(m.Amount))).ToList());
    }
}

/// <summary>GET /v1/cash-sessions: the sessions, newest first</summary>
public sealed class ListCashSessions(AppDbContext db) : EndpointWithoutRequest<List<CashSessionResponse>>
{
    public override void Configure()
    {
        Get("/v1/cash-sessions");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await Resolve<Authenticator>().Caller();
        caller.Company();
        CashSessions.Active(caller);
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var where = new SqlText("true");
        if (parameters.Uuid("storeId") is { } store)
        {
            where.Append($" and t.store_id = {store}");
        }
        if (parameters.Get("status") is { Length: > 0 } status)
        {
            where.Append($" and t.status = {status}");
        }
        var operatorId = caller.Can(CashSessions.ReadAll) ? parameters.Uuid("operatorId") : caller.UserId;
        if (operatorId is { } op)
        {
            where.Append($" and t.operator_id = {op}");
        }
        var sql = db.Sql;
        var total = await sql.Scalar<long>(new SqlText("select count(*) from cash_session t where t.tenant_id = ").Value(sql.TenantId)
            .Push(" and ").Also(x => Crud.Append(x, where)), ct);
        var list = await sql.List<CashSession>(sql.From<CashSession>().Push(" and ").Also(x => Crud.Append(x, where))
            .Push(" order by t.opened_at desc, t.id desc limit ").Value(size).Push(" offset ").Value(page * size), ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        await Send.OkAsync(list.Select(CashSessionResponse.Of).ToList(), ct);
    }
}

/// <summary>GET /v1/cash-sessions/current?storeId=: the open session of the user in the store</summary>
public sealed class CurrentCashSession(AppDbContext db) : EndpointWithoutRequest<CashSessionResponse>
{
    public override void Configure()
    {
        Get("/v1/cash-sessions/current");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await Resolve<Authenticator>().Caller();
        caller.Company();
        CashSessions.Active(caller);
        var store = QueryParams.Of(HttpContext.Request).Uuid("storeId")
            ?? throw Problem.Invalid("storeId", "Informe a loja.").ToException();
        caller.RequireStore(store);
        var session = await db.Sql.First<CashSession>($"t.store_id = {store} and t.status = 'open' and t.operator_id = {caller.UserId}", ct: ct)
            ?? throw Problem.NotFound().ToException();
        await Send.OkAsync(CashSessionResponse.Of(session), ct);
    }
}

public sealed class GetCashSession(AppDbContext db) : Endpoint<RecordPath, CashSessionResponse>
{
    public override void Configure()
    {
        Get("/v1/cash-sessions/{recordId}");
    }

    public override async Task HandleAsync(RecordPath path, CancellationToken ct)
    {
        var caller = await Resolve<Authenticator>().Caller();
        var id = Ids.FromPath(path.RecordId);
        caller.Company();
        CashSessions.Active(caller);
        await Send.OkAsync(CashSessionResponse.Of(await CashSessions.Find(db, caller, id, ct)), ct);
    }
}

/// <summary>POST /v1/cash-sessions/open (201)</summary>
public sealed class OpenCashSession(AppDbContext db, Writes writes, Ledger ledger, AuditTrail trail)
    : Endpoint<OpenRequest, CashSessionResponse>
{
    public override void Configure()
    {
        Post("/v1/cash-sessions/open");
    }

    public override async Task HandleAsync(OpenRequest r, CancellationToken ct)
    {
        var caller = await this.Caller("cash_sessions.open");
        var session = new CashSession { Id = Ids.New() };
        await using (var write = await writes.Begin(caller.CompanyId, caller.UserId, ct))
        {
            var store = r.StoreId!.Value;
            caller.RequireStore(store);
            if (!await db.Sql.Exists<Store>($"t.id = {store}", ct))
            {
                throw Problem.Invalid("storeId", "Loja não encontrada.").ToException();
            }
            await ledger.RequireAccount(r.FinancialAccountId, "financialAccountId");
            var account = r.FinancialAccountId!.Value;
            if ((await db.Sql.Find<FinancialAccount>(account, ct))!.Kind != "cash")
            {
                throw Problem.Invalid("financialAccountId", "Informe uma conta do tipo caixa.").ToException();
            }
            if (await db.Sql.Exists<CashSession>($"t.operator_id = {caller.UserId} and t.store_id = {store} and t.status = 'open'", ct))
            {
                throw Problem.Conflict("cash_session_open", "Você já tem um caixa aberto nesta loja.").ToException();
            }
            var opening = Ledger.Round(r.OpeningAmount ?? 0);
            session.StoreId = store;
            session.FinancialAccountId = account;
            session.OperatorId = caller.UserId;
            session.Status = "open";
            session.OpenedAt = Clock.Now();
            session.OpeningAmount = opening;
            await db.Sql.Insert(session, ct);
            trail.Record(CashSessionResponse.EntityName, session.Id, RevType.Create, CashSessionResponse.Of(session));
            if (r.FromAccountId is { } from && opening > 0)
            {
                await ledger.RequireAccount(from, "fromAccountId");
                if (from == account)
                {
                    throw Problem.Invalid("fromAccountId", "A origem deve ser outra conta.").ToException();
                }
                foreach (var (side, direction) in new[] { (from, Ledger.Debit), (account, Ledger.Credit) })
                {
                    var t = Ledger.NewTransaction(side, direction, opening, "cash_opening", "Abertura de caixa");
                    t.CashSessionId = session.Id;
                    await ledger.Post(t);
                }
            }
            await write.Commit(ct);
        }
        HttpContext.Response.Headers.Location = Origin.Base(HttpContext.Request) + "/v1/cash-sessions/" + session.Id;
        await Send.ResponseAsync(CashSessionResponse.Of(await CashSessions.Find(db, caller, session.Id, ct)), 201, ct);
    }
}

/// <summary>A withdrawal (sangria) or a supply (suprimento) of the open session</summary>
public abstract class MoveCash(AppDbContext db, Writes writes, Ledger ledger) : Endpoint<MoveRequest, TransactionResponse>
{
    protected abstract string Direction { get; }
    protected abstract string Kind { get; }
    protected abstract string Label { get; }

    public override async Task HandleAsync(MoveRequest r, CancellationToken ct)
    {
        var caller = await Resolve<Authenticator>().Caller();
        var id = Ids.FromPath(Route<string>("recordId", isRequired: false));
        caller.Require("cash_sessions.open");
        caller.Company();
        CashSessions.Active(caller);
        FinancialTransaction posted;
        await using (var write = await writes.Begin(caller.CompanyId, caller.UserId, ct))
        {
            var session = await CashSessions.LockOwnOpen(db, caller, id);
            var description = r.Description?.Trim() is { Length: > 0 } text ? Label + ": " + text : Label;
            var t = Ledger.NewTransaction(session.FinancialAccountId, Direction, r.Amount!.Value, Kind, description);
            t.CashSessionId = session.Id;
            posted = await ledger.Post(t);
            await write.Commit(ct);
        }
        await Send.OkAsync(TransactionResponse.Of(posted), ct);
    }
}

public sealed class CashWithdrawal(AppDbContext db, Writes writes, Ledger ledger) : MoveCash(db, writes, ledger)
{
    protected override string Direction => Ledger.Debit;
    protected override string Kind => "cash_withdrawal";
    protected override string Label => "Sangria";

    public override void Configure()
    {
        Post("/v1/cash-sessions/{recordId}/withdrawal");
    }
}

public sealed class CashSupply(AppDbContext db, Writes writes, Ledger ledger) : MoveCash(db, writes, ledger)
{
    protected override string Direction => Ledger.Credit;
    protected override string Kind => "cash_supply";
    protected override string Label => "Suprimento";

    public override void Configure()
    {
        Post("/v1/cash-sessions/{recordId}/supply");
    }
}

/// <summary>GET /v1/cash-sessions/{id}/summary: the totals by payment method and the cash expected</summary>
public sealed class CashSessionSummary(AppDbContext db) : Endpoint<RecordPath, CashSummary>
{
    public override void Configure()
    {
        Get("/v1/cash-sessions/{recordId}/summary");
    }

    public override async Task HandleAsync(RecordPath path, CancellationToken ct)
    {
        var caller = await Resolve<Authenticator>().Caller();
        var id = Ids.FromPath(path.RecordId);
        var checkedCaller = await this.Caller("cash_sessions.open");
        var session = await CashSessions.Find(db, checkedCaller, id, ct);
        var summary = await CashSessions.SummaryOf(db, session);
        // It does not stop the closing: a phone may be lost
        var devices = (await db.Sql.List<SyncDevice>($"t.user_id = {session.OperatorId} and t.pending > 0 and t.revoked_at is null", "t.number", ct))
            .Select(d => new PendingDevice(d.Id, d.Number, d.Name, d.Platform, d.Pending, d.LastSeenAt)).ToList();
        await Send.OkAsync(summary with { PendingDevices = devices }, ct);
    }
}

/// <summary>POST /v1/cash-sessions/{id}/close: the difference to the expected amount is posted</summary>
public sealed class CloseCashSession(AppDbContext db, Writes writes, Ledger ledger, AuditTrail trail)
    : Endpoint<CloseRequest, CashSessionResponse>
{
    public override void Configure()
    {
        Post("/v1/cash-sessions/{recordId}/close");
    }

    public override async Task HandleAsync(CloseRequest r, CancellationToken ct)
    {
        var caller = await Resolve<Authenticator>().Caller();
        var id = Ids.FromPath(Route<string>("recordId", isRequired: false));
        caller.Require("cash_sessions.close");
        caller.Company();
        CashSessions.Active(caller);
        await using (var write = await writes.Begin(caller.CompanyId, caller.UserId, ct))
        {
            var session = await CashSessions.LockOwnOpen(db, caller, id);
            var summary = await CashSessions.SummaryOf(db, session);
            var declared = Ledger.Round(r.ClosingAmountDeclared!.Value);
            var difference = Ledger.Round(declared - summary.Expected);
            session.ClosingAmountExpected = summary.Expected;
            session.ClosingAmountDeclared = declared;
            session.Difference = difference;
            session.ClosingSummary = JsonConventions.Serialize(summary.Methods);
            session.Notes = r.Notes;
            if (difference != 0)
            {
                var (direction, label) = difference > 0 ? (Ledger.Credit, "Sobra de caixa") : (Ledger.Debit, "Falta de caixa");
                var t = Ledger.NewTransaction(session.FinancialAccountId, direction, Math.Abs(difference), "cash_closing_adjustment", label);
                t.CashSessionId = session.Id;
                await ledger.Post(t);
            }
            session.Status = "closed";
            session.ClosedAt = Clock.Now();
            await db.Sql.Update(session, ct);
            trail.Record(CashSessionResponse.EntityName, session.Id, RevType.Update, CashSessionResponse.Of(session));
            await write.Commit(ct);
        }
        await Send.OkAsync(CashSessionResponse.Of(await CashSessions.Find(db, caller, id, ct)), ct);
    }
}
