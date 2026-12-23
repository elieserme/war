using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Sales;

public static partial class SalesEndpoints
{
    private static async Task<IResult> ReturnsAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "sales.read", ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        await FindVisibleForUpdateAsync(tx, caller, id, ct);
        await using var cmd = tx.CreateCommand("""
            select body from operation_receipt
            where tenant_id=$1 and company_uuid=$2 and document_id=$3 and kind='sale_return' and deleted_at is null
            order by created_at desc,id desc
            """);
        OperationReceipt.Scope(cmd, caller);
        cmd.Parameters.AddWithValue(id);
        var list = new JsonArray();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(JsonNode.Parse(r.GetString(0)));
        return Results.Text(list.ToJsonString(), "application/json");
    }

    private static async Task<IResult> ReturnAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "sales.cancel", ct);
        var input = await GenericCrudEngine.ReadJsonObjectAsync(ctx, ct);
        var operation = OperationReceipt.Id(input);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var original = await FindVisibleForUpdateAsync(tx, caller, id, ct);
        var receipt = new OperationReceipt(caller, operation, "sale_return", id, input);
        if (await receipt.ReplayAsync(tx, ct) is { } previous) return previous;
        var order = original.Clone();
        var returned = order.GetDecimal("returnedAmount");
        if (OperationReceipt.Number(input, "expectedReturnedAmount", 2) != returned)
            throw ProblemException.Conflict("return_changed", "O saldo da venda mudou.");
        if (order.GetString("status") != "completed" || order.GetGuid("serviceOrderId") != null)
            throw ProblemException.Conflict("settlement_required", "Confira a venda e o pagamento.");
        await CheckReturnAsync(tx, caller, id, order.GetDecimal("total"), ct);
        if (input["reason"] is not JsonValue v || !v.TryGetValue<string>(out var reason) ||
            reason.Trim().Length is < 1 or > 500) throw ProblemException.Invalid("reason", "Informe o motivo.");
        reason = reason.Trim();
        var child = OrderSpec.Children[0];
        var lines = new List<StockLine>();
        var items = new JsonArray();
        var seen = new HashSet<Guid>();
        var amount = 0m;
        foreach (var item in OperationReceipt.Lines(input))
        {
            var lineId = OperationReceipt.Id(item, "saleItemId");
            var row = order.Children[0].FirstOrDefault(r => r.Id == lineId);
            if (row == null || !seen.Add(lineId)) throw ProblemException.Invalid("items", "Item inválido ou duplicado.");
            var qty = OperationReceipt.Number(item, "quantity");
            var sold = (decimal)row.Get(child, "quantity")!;
            var before = (decimal)row.Get(child, "returnedQuantity")!;
            var lots = StockService.ItemLots(child, row);
            if (qty <= 0 || before + qty > sold || lots.Count > 0 && qty != sold)
                throw ProblemException.Conflict("quantity_exceeds_sale", "Confira o saldo e os lotes da venda.");
            var net = (decimal)row.Get(child, "total")! - (decimal)row.Get(child, "apportionedDiscount")!;
            // Cumulative rounding preserves the final cent across partial returns.
            decimal Portion(decimal units) => decimal.Round(net * units / sold, 2, MidpointRounding.AwayFromZero);
            amount += Portion(before + qty) - Portion(before);
            row.Set(child, "returnedQuantity", before + qty);
            lines.Add(new((Guid)row.Get(child, "productId")!, qty, (decimal?)row.Get(child, "unitCost"), Lots: lots));
            items.Add((JsonNode)new JsonObject { ["saleItemId"] = lineId.ToString(), ["quantity"] = qty });
        }
        if (amount <= 0 || amount + returned > order.GetDecimal("total") ||
            amount != OperationReceipt.Number(input, "expectedAmount", 2))
            throw ProblemException.Conflict("return_changed", "O valor da devolução mudou.");

        Guid session, account;
        decimal opening;
        await using (var cash = tx.CreateCommand("""
            select id, financial_account_id, opening_amount from cash_session
            where tenant_id=$1 and company_uuid=$2 and store_id=$3 and operator_id=$4 and status='open' for update
            """))
        {
            OperationReceipt.Scope(cash, caller);
            cash.Parameters.AddWithValue(order.GetGuid("storeId")!.Value);
            cash.Parameters.AddWithValue(caller.UserId);
            await using var reader = await cash.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) throw ProblemException.Conflict("cash_session_required", "Abra seu caixa na loja.");
            session = reader.GetGuid(0);
            account = reader.GetGuid(1);
            opening = reader.GetDecimal(2);
        }
        var summary = await CashSessionsEndpoints.ComputeSummaryAsync(tx.Connection, tx.Transaction, caller.CompanyId,
            session, "open", caller.UserId, opening, ct);
        if (amount > decimal.Parse(summary.Expected, CultureInfo.InvariantCulture))
            throw ProblemException.Conflict("insufficient_cash", "Caixa insuficiente para a devolução.");
        await StockService.MoveLinesAsync(tx, order.GetGuid("warehouseId")!.Value, StockService.DirectionIn,
            new("sale_return", "sale_return", operation), lines, false, ct);
        var posting = await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(account,
            FinanceLedgerService.Debit, amount, "cash_withdrawal", $"Devolução {order.GetString("code")} · {operation}",
            CashSessionId: session), ct);
        order.Set("returnedAmount", amount + returned);
        await GenericCrudEngine.UpdateRecordAsync(tx, original, order, ct);
        var result = new JsonObject { ["id"] = operation, ["saleId"] = id, ["actorId"] = caller.UserId,
            ["amount"] = amount.ToString("F2", CultureInfo.InvariantCulture), ["reason"] = reason,
            ["cashSessionId"] = session, ["transactionId"] = posting, ["createdAt"] = tx.Now, ["items"] = items };
        return await receipt.FinishAsync(tx, result, ct, 201);
    }

    private static async Task CheckReturnAsync(DbWriteTx tx, CallerContext caller, Guid sale, decimal total, CancellationToken ct)
    {
        await using var cmd = tx.CreateCommand("""
            select coalesce(sum(paid_amount),0),bool_and(status='paid')
            from (select paid_amount,status from financial_title
                  where tenant_id=$1 and company_uuid=$2 and source_type='sales_order' and source_id=$3
                  and deleted_at is null and status <> 'cancelled' for update) paid
            """);
        OperationReceipt.Scope(cmd, caller);
        cmd.Parameters.AddWithValue(sale);
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct) || r.GetDecimal(0) < total || r.IsDBNull(1) || !r.GetBoolean(1))
                throw ProblemException.Conflict("settlement_required", "A venda precisa estar paga.");
        }
        await using var fiscal = tx.CreateCommand("""
            select kind from fiscal_document where tenant_id=$1 and company_uuid=$2 and source_type='sales_order'
                and source_id=$3 and deleted_at is null and (kind='nfse' or cancel_requested_at is not null or cancelled_at is not null)
            union all
            select 'nfce' from nfce_contingency n join nfce_dispatch d
              on (n.tenant_id,n.company_uuid,n.store_id,n.id)=(d.tenant_id,d.company_uuid,d.store_id,d.document_id)
              where n.tenant_id=$1 and n.company_uuid=$2 and n.sale_id=$3 and n.deleted_at is null and d.deleted_at is null
                and d.cancel_status is not null and d.cancel_status <> 'rejected'
            limit 1
            """);
        OperationReceipt.Scope(fiscal, caller);
        fiscal.Parameters.AddWithValue(sale);
        if (await fiscal.ExecuteScalarAsync(ct) is string kind)
            throw ProblemException.Conflict(kind == "nfse" ? "nfse_dispatch_conflict" : kind + "_cancellation_conflict",
                "Confira a situação do documento fiscal antes de devolver.");
    }
}
