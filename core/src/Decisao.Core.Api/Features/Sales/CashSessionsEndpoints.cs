using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Sales;

public sealed record OpenCashSessionRequest(
    [property: Required] Guid? StoreId,
    [property: Required] Guid? FinancialAccountId,
    decimal OpeningAmount = 0m,
    [property: StringLength(1000)] string? Notes = null);

public sealed record CashMovementRequest(
    [property: Required] decimal? Amount,
    [property: StringLength(255)] string? Description);

public sealed record CloseCashSessionRequest(
    [property: Required] decimal? DeclaredAmount,
    [property: StringLength(1000)] string? Notes);

public sealed record CashMethodTotal(
    [property: JsonPropertyName("paymentMethodId")] Guid PaymentMethodId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("total")] string Total,
    [property: JsonPropertyName("count")] long Count);

public sealed record CashSessionSummaryResponse(
    [property: JsonPropertyName("sessionId")] Guid SessionId,
    [property: JsonPropertyName("openingAmount")] string OpeningAmount,
    [property: JsonPropertyName("cashSales")] string CashSales,
    [property: JsonPropertyName("supplies")] string Supplies,
    [property: JsonPropertyName("withdrawals")] string Withdrawals,
    [property: JsonPropertyName("expectedAmount")] string ExpectedAmount,
    [property: JsonPropertyName("byMethod")] CashMethodTotal[] ByMethod);

public sealed record CashSessionResponse(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("storeId")] Guid StoreId,
    [property: JsonPropertyName("financialAccountId")] Guid FinancialAccountId,
    [property: JsonPropertyName("operatorId")] Guid OperatorId,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("openedAt")] string OpenedAt,
    [property: JsonPropertyName("openingAmount")] string OpeningAmount,
    [property: JsonPropertyName("closedAt")] string? ClosedAt,
    [property: JsonPropertyName("closingAmountDeclared")] string? ClosingAmountDeclared,
    [property: JsonPropertyName("closingAmountExpected")] string? ClosingAmountExpected,
    [property: JsonPropertyName("difference")] string? Difference,
    [property: JsonPropertyName("notes")] string? Notes,
    [property: JsonPropertyName("lateCash")] string LateCash);

/// <summary>
/// Port of api/internal/sales/cash.go: PDV cash sessions (/v1/cash-sessions).
/// </summary>
public static class CashSessionsEndpoints
{
    public const string ReadAllPermission = "cash_sessions.read_all";

    public static void MapCashSessionsEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/cash-sessions").WithTags("CashSessions");

        group.MapGet("", ListSessionsAsync).WithSummary("List cash sessions");
        group.MapGet("/current", GetCurrentSessionAsync).WithSummary("Get current operator's open cash session for a store");
        group.MapPost("/open", OpenSessionAsync).WithSummary("Open a new cash session");
        group.MapGet("/{id:guid}", GetSessionAsync).WithSummary("Get cash session by id");
        group.MapPost("/{id:guid}/withdrawal", (HttpContext ctx, Guid id, CashMovementRequest req, DbSession db, CancellationToken ct) =>
            MoveCashAsync(ctx, id, req, FinanceLedgerService.Debit, "cash_withdrawal", "Sangria", db, ct))
            .WithSummary("Record a cash withdrawal (sangria)");
        group.MapPost("/{id:guid}/supply", (HttpContext ctx, Guid id, CashMovementRequest req, DbSession db, CancellationToken ct) =>
            MoveCashAsync(ctx, id, req, FinanceLedgerService.Credit, "cash_supply", "Suprimento", db, ct))
            .WithSummary("Record a cash supply (suprimento)");
        group.MapGet("/{id:guid}/summary", GetSummaryAsync).WithSummary("Get real-time cash session totals by payment method");
        group.MapPost("/{id:guid}/close", CloseSessionAsync).WithSummary("Close cash session and post closing difference");
    }

    private static async Task<IResult> ListSessionsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var paging = PageRequest.Parse(ctx.Request.Query);

        Guid? storeId = TryGuid(ctx.Request.Query["storeId"].FirstOrDefault(), "storeId");
        var status = ctx.Request.Query["status"].FirstOrDefault();
        Guid? operatorId = caller.Can(ReadAllPermission)
            ? TryGuid(ctx.Request.Query["operatorId"].FirstOrDefault(), "operatorId")
            : caller.UserId;

        var (items, total) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var where = new SqlQueryBuilder(" where tenant_id = ").Bind(caller.CompanyId);
            if (storeId.HasValue) where.Push(" and store_id = ").Bind(storeId.Value);
            if (!string.IsNullOrEmpty(status)) where.Push(" and status = ").Bind(status);
            if (operatorId.HasValue) where.Push(" and operator_id = ").Bind(operatorId.Value);
            if (caller.HasStoreRestriction) where.Push(" and store_id = any(").Bind(caller.Access.StoreIds).Push(")");

            var whereSql = where.Sql;
            await using var batch = new NpgsqlBatch(conn);

            var countCmd = new NpgsqlBatchCommand($"select count(*) from cash_session {whereSql}");
            for (var i = 0; i < where.Parameters.Count; i++) countCmd.Parameters.AddWithValue(where.Parameters[i] ?? DBNull.Value);
            batch.BatchCommands.Add(countCmd);

            var sel = new NpgsqlBatchCommand($"""
                select id, store_id, financial_account_id, operator_id, status, opened_at, opening_amount,
                       closed_at, closing_amount_declared, closing_amount_expected, difference, notes, late_cash
                from cash_session
                {whereSql}
                order by opened_at desc, id desc
                offset {paging.Offset} limit {paging.Size}
                """);
            for (var i = 0; i < where.Parameters.Count; i++) sel.Parameters.AddWithValue(where.Parameters[i] ?? DBNull.Value);
            batch.BatchCommands.Add(sel);

            await using var r = await batch.ExecuteReaderAsync(token);
            var count = await r.ReadAsync(token) ? r.GetInt64(0) : 0L;
            await r.NextResultAsync(token);

            var list = new List<CashSessionResponse>((int)Math.Min(paging.Size, 64));
            while (await r.ReadAsync(token)) list.Add(ReadSession(r));
            return (list.ToArray(), count);
        }, ct);

        PaginationHeaders.Apply(ctx, paging, total);
        return Results.Ok(items);
    }

    private static async Task<IResult> GetCurrentSessionAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var storeId = TryGuid(ctx.Request.Query["storeId"].FirstOrDefault(), "storeId")
            ?? throw ProblemException.Invalid("storeId", "Informe a loja.");
        caller.RequireStoreAccess(storeId);

        var session = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select id, store_id, financial_account_id, operator_id, status, opened_at, opening_amount,
                       closed_at, closing_amount_declared, closing_amount_expected, difference, notes, late_cash
                from cash_session
                where tenant_id = $1 and store_id = $2 and operator_id = $3 and status = 'open'
                order by opened_at desc limit 1
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(storeId);
            cmd.Parameters.AddWithValue(caller.UserId);
            await using var r = await cmd.ExecuteReaderAsync(token);
            return await r.ReadAsync(token) ? ReadSession(r) : null;
        }, ct);

        return session is null ? throw ProblemException.NotFound("Nenhum caixa aberto nesta loja.") : Results.Ok(session);
    }

    private static async Task<IResult> GetSessionAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var session = await FindSessionAsync(db, caller, id, ct);
        return Results.Ok(session);
    }

    private static async Task<IResult> OpenSessionAsync(HttpContext ctx, OpenCashSessionRequest req, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "cash_sessions.open", ct);
        if (req.StoreId is null) throw ProblemException.Invalid("storeId", "Informe a loja.");
        if (req.FinancialAccountId is null) throw ProblemException.Invalid("financialAccountId", "Informe a conta de caixa.");
        if (req.OpeningAmount < 0m) throw ProblemException.Invalid("openingAmount", "O fundo de troco não pode ser negativo.");

        caller.RequireStoreAccess(req.StoreId.Value);

        var id = Guid.CreateVersion7();
        await using (var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct))
        {
            await using (var dup = tx.CreateCommand("select exists (select 1 from cash_session where tenant_id = $1 and store_id = $2 and operator_id = $3 and status = 'open')"))
            {
                dup.Parameters.AddWithValue(caller.CompanyId);
                dup.Parameters.AddWithValue(req.StoreId.Value);
                dup.Parameters.AddWithValue(caller.UserId);
                if ((bool)(await dup.ExecuteScalarAsync(ct))!)
                    throw ProblemException.Conflict("session_already_open", "Já existe um caixa aberto para este operador nesta loja.");
            }

            await using (var acc = tx.CreateCommand("select kind from financial_account where tenant_id = $1 and id = $2 and active"))
            {
                acc.Parameters.AddWithValue(caller.CompanyId);
                acc.Parameters.AddWithValue(req.FinancialAccountId.Value);
                if (await acc.ExecuteScalarAsync(ct) is null)
                    throw ProblemException.Invalid("financialAccountId", "Conta financeira não encontrada ou inativa.");
            }

            await using (var ins = tx.CreateCommand("""
                insert into cash_session (
                    tenant_id, id, store_id, financial_account_id, operator_id, status, opened_at,
                    opening_amount, notes, late_cash, created_at, created_by, updated_at, updated_by)
                values ($1, $2, $3, $4, $5, 'open', $6, $7, $8, 0.00, $6, $5, $6, $5)
                """))
            {
                ins.Parameters.AddWithValue(caller.CompanyId);
                ins.Parameters.AddWithValue(id);
                ins.Parameters.AddWithValue(req.StoreId.Value);
                ins.Parameters.AddWithValue(req.FinancialAccountId.Value);
                ins.Parameters.AddWithValue(caller.UserId);
                ins.Parameters.AddWithValue(tx.Now);
                ins.Parameters.AddWithValue(FinanceLedgerService.Scale2(req.OpeningAmount));
                ins.Parameters.AddWithValue((object?)req.Notes ?? DBNull.Value);
                await ins.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
        }

        var created = await FindSessionAsync(db, caller, id, ct);
        return Results.Json(created, AppJsonContext.Default.CashSessionResponse, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> MoveCashAsync(
        HttpContext ctx,
        Guid id,
        CashMovementRequest req,
        string direction,
        string kind,
        string defaultLabel,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "cash_sessions.open", ct);
        if (req.Amount is null || req.Amount <= 0m)
            throw ProblemException.Invalid("amount", "O valor deve ser maior que zero.");

        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        Guid accountId, storeId, operatorId;
        string status;
        await using (var sel = tx.CreateCommand("select financial_account_id, store_id, operator_id, status from cash_session where tenant_id = $1 and id = $2 for update"))
        {
            sel.Parameters.AddWithValue(caller.CompanyId);
            sel.Parameters.AddWithValue(id);
            await using var r = await sel.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw ProblemException.NotFound();
            accountId = r.GetGuid(0);
            storeId = r.GetGuid(1);
            operatorId = r.GetGuid(2);
            status = r.GetString(3);
        }

        caller.RequireStoreAccess(storeId);
        if (operatorId != caller.UserId && !caller.Can(ReadAllPermission))
            throw ProblemException.Forbidden("forbidden", "Sem acesso a este caixa.");
        if (status != "open")
            throw ProblemException.Conflict("session_closed", "O caixa já está fechado.");

        var desc = string.IsNullOrWhiteSpace(req.Description) ? defaultLabel : req.Description.Trim();
        await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
            AccountId: accountId,
            Direction: direction,
            Amount: req.Amount.Value,
            Kind: kind,
            Description: desc,
            CashSessionId: id), ct);

        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> GetSummaryAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var session = await FindSessionAsync(db, caller, id, ct);

        var summary = await db.ReadAsync(caller.CompanyId, (conn, token) =>
            ComputeSummaryAsync(conn, null, caller.CompanyId, id, decimal.Parse(session.OpeningAmount, CultureInfo.InvariantCulture), token), ct);

        return Results.Ok(summary);
    }

    private static async Task<IResult> CloseSessionAsync(HttpContext ctx, Guid id, CloseCashSessionRequest req, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "cash_sessions.close", ct);
        if (req.DeclaredAmount is null || req.DeclaredAmount < 0m)
            throw ProblemException.Invalid("declaredAmount", "Informe o valor conferido (>= 0).");

        await using (var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct))
        {
            Guid accountId, storeId, operatorId;
            string status;
            decimal openingAmount;
            await using (var sel = tx.CreateCommand("select financial_account_id, store_id, operator_id, status, opening_amount from cash_session where tenant_id = $1 and id = $2 for update"))
            {
                sel.Parameters.AddWithValue(caller.CompanyId);
                sel.Parameters.AddWithValue(id);
                await using var r = await sel.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct)) throw ProblemException.NotFound();
                accountId = r.GetGuid(0);
                storeId = r.GetGuid(1);
                operatorId = r.GetGuid(2);
                status = r.GetString(3);
                openingAmount = r.GetDecimal(4);
            }

            caller.RequireStoreAccess(storeId);
            if (operatorId != caller.UserId && !caller.Can(ReadAllPermission))
                throw ProblemException.Forbidden("forbidden", "Sem acesso a este caixa.");
            if (status != "open")
                throw ProblemException.Conflict("session_closed", "O caixa já está fechado.");

            var summary = await ComputeSummaryAsync(tx.Connection, tx.Transaction, caller.CompanyId, id, openingAmount, ct);
            var expected = decimal.Parse(summary.ExpectedAmount, CultureInfo.InvariantCulture);
            var declared = FinanceLedgerService.Scale2(req.DeclaredAmount.Value);
            var diff = FinanceLedgerService.Scale2(declared - expected);

            if (diff != 0m)
            {
                var dir = diff > 0m ? FinanceLedgerService.Credit : FinanceLedgerService.Debit;
                var label = diff > 0m ? "Sobra de caixa" : "Falta de caixa";
                await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                    AccountId: accountId,
                    Direction: dir,
                    Amount: Math.Abs(diff),
                    Kind: "cash_closing_adjustment",
                    Description: label,
                    CashSessionId: id), ct);
            }

            var summaryJson = JsonSerializer.Serialize(summary.ByMethod, AppJsonContext.Default.CashMethodTotalArray);
            await using (var upd = tx.CreateCommand("""
                update cash_session
                set status = 'closed', closed_at = $1, closing_amount_declared = $2,
                    closing_amount_expected = $3, difference = $4, closing_summary = $5,
                    notes = coalesce($6, notes), updated_at = $1, updated_by = $7
                where tenant_id = $8 and id = $9
                """))
            {
                upd.Parameters.AddWithValue(tx.Now);
                upd.Parameters.AddWithValue(declared);
                upd.Parameters.AddWithValue(expected);
                upd.Parameters.AddWithValue(diff);
                upd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = summaryJson });
                upd.Parameters.AddWithValue((object?)req.Notes ?? DBNull.Value);
                upd.Parameters.AddWithValue(caller.UserId);
                upd.Parameters.AddWithValue(caller.CompanyId);
                upd.Parameters.AddWithValue(id);
                await upd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
        }

        var closed = await FindSessionAsync(db, caller, id, ct);
        return Results.Ok(closed);
    }

    private static async Task<CashSessionSummaryResponse> ComputeSummaryAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        string tenantId,
        Guid sessionId,
        decimal openingAmount,
        CancellationToken ct)
    {
        decimal supplies = 0m, withdrawals = 0m, cashSales = 0m;
        var byMethod = new List<CashMethodTotal>();

        await using (var txCmd = new NpgsqlCommand("""
            select coalesce(sum(amount) filter (where kind = 'cash_supply'), 0),
                   coalesce(sum(amount) filter (where kind = 'cash_withdrawal'), 0)
            from financial_transaction
            where tenant_id = $1 and cash_session_id = $2 and reversed_at is null
            """, conn, tx))
        {
            txCmd.Parameters.AddWithValue(tenantId);
            txCmd.Parameters.AddWithValue(sessionId);
            await using var r = await txCmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                supplies = r.GetDecimal(0);
                withdrawals = r.GetDecimal(1);
            }
        }

        await using (var salesCmd = new NpgsqlCommand("""
            select pm.id, pm.name, pm.kind, coalesce(sum(p.amount), 0), count(*)
            from sales_order_payment p
            join sales_order o on o.tenant_id = p.tenant_id and o.id = p.sales_order_id
            join payment_method pm on pm.tenant_id = p.tenant_id and pm.id = p.payment_method_id
            where p.tenant_id = $1 and o.cash_session_id = $2 and o.status = 'completed'
            group by pm.id, pm.name, pm.kind
            order by pm.name
            """, conn, tx))
        {
            salesCmd.Parameters.AddWithValue(tenantId);
            salesCmd.Parameters.AddWithValue(sessionId);
            await using var r = await salesCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var kind = r.GetString(2);
                var total = r.GetDecimal(3);
                if (kind == "cash") cashSales += total;
                byMethod.Add(new CashMethodTotal(r.GetGuid(0), r.GetString(1), kind, Money(total), r.GetInt64(4)));
            }
        }

        var expected = FinanceLedgerService.Scale2(openingAmount + cashSales + supplies - withdrawals);
        return new CashSessionSummaryResponse(
            sessionId,
            Money(openingAmount),
            Money(cashSales),
            Money(supplies),
            Money(withdrawals),
            Money(expected),
            [.. byMethod]);
    }

    private static async Task<CashSessionResponse> FindSessionAsync(DbSession db, CallerContext caller, Guid id, CancellationToken ct)
    {
        var session = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select id, store_id, financial_account_id, operator_id, status, opened_at, opening_amount,
                       closed_at, closing_amount_declared, closing_amount_expected, difference, notes, late_cash
                from cash_session where tenant_id = $1 and id = $2
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(id);
            await using var r = await cmd.ExecuteReaderAsync(token);
            return await r.ReadAsync(token) ? ReadSession(r) : null;
        }, ct) ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(session.StoreId);
        if (session.OperatorId != caller.UserId && !caller.Can(ReadAllPermission))
            throw ProblemException.Forbidden("forbidden", "Sem acesso a este caixa.");

        return session;
    }

    private static CashSessionResponse ReadSession(NpgsqlDataReader r) => new(
        r.GetGuid(0),
        r.GetGuid(1),
        r.GetGuid(2),
        r.GetGuid(3),
        r.GetString(4),
        r.GetFieldValue<DateTimeOffset>(5).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
        Money(r.GetDecimal(6)),
        r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
        r.IsDBNull(8) ? null : Money(r.GetDecimal(8)),
        r.IsDBNull(9) ? null : Money(r.GetDecimal(9)),
        r.IsDBNull(10) ? null : Money(r.GetDecimal(10)),
        r.IsDBNull(11) ? null : r.GetString(11),
        Money(r.GetDecimal(12)));

    private static Guid? TryGuid(string? raw, string name)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!Guid.TryParse(raw.Trim(), out var id))
            throw ProblemException.BadRequest($"Valor inválido no filtro '{name}'.");
        return id;
    }

    private static string Money(decimal value) =>
        FinanceLedgerService.Scale2(value).ToString("0.00", CultureInfo.InvariantCulture);
}
