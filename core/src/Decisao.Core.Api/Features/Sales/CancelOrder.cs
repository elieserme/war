using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Sales;

public static partial class SalesEndpoints
{
    public const int CancelWindowDays = 7;

    private static async Task<IResult> CancelOrderAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "sales.cancel", ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, ct);
        var reason = AuthParitySupport.OptionalString(body, "reason")?.Trim();
        if (string.IsNullOrWhiteSpace(reason))
            throw ProblemException.Invalid("reason", "não deve estar em branco");
        if (reason.Length > 1000)
            throw ProblemException.Invalid("reason", "deve ter no máximo 1000 caracteres");

        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await FindVisibleForUpdateAsync(tx, caller, id, ct);

        if (existing.GetDecimal("returnedAmount") > 0)
            throw ProblemException.Conflict("sale_returned", "Venda com devoluções não pode ser cancelada.");
        var order = existing.Clone();
        var status = order.GetString("status") ?? string.Empty;
        var warehouseId = order.GetGuid("warehouseId")!.Value;
        var lines = ExtractStockLines(order);

        if (status == "confirmed")
        {
            await StockService.ReleaseAsync(tx, warehouseId, lines, ct);
        }
        else if (status == "completed")
        {
            var completedAt = order.GetInstant("completedAt");
            if (completedAt.HasValue && (tx.Now - completedAt.Value).TotalDays > CancelWindowDays)
                throw ProblemException.Conflict("cancel_window_expired", $"Vendas concluídas há mais de {CancelWindowDays} dias não podem ser canceladas.");

            var notes = $"Cancelamento de {order.GetString("code")}";
            var itemSpec = OrderSpec.Children[0];
            var returnLines = order.Children[0].Select(r => new StockLine(
                (Guid)r.Get(itemSpec, "productId")!,
                (decimal)r.Get(itemSpec, "quantity")!,
                (decimal?)r.Get(itemSpec, "unitCost"),
                notes,
                StockService.ItemLots(itemSpec, r))).ToArray();

            await StockService.MoveLinesAsync(
                tx, warehouseId, StockService.DirectionIn,
                new StockMoveSource("sale_return", "sales_order", id, LotsOptional: true), returnLines, allowNegative: true, ct);

            await UndoSalesChargesAsync(tx, "sales_order", id, reason, ct);
        }
        else if (status is not ("draft" or "quote" or "expired"))
        {
            throw GenericCrudEngine.InvalidDocumentStatus(status, "cancelar");
        }

        order.Set("status", "cancelled");
        order.Set("cancelledAt", tx.Now);
        order.Set("cancelReason", reason);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, order, ct);
        await tx.CommitAsync(ct);

        return GenericCrudEngine.WriteRecordResult(caller, order, ctx.RequestServices);
    }

    // Reverse immediate postings. A receivable settled separately must be reversed by finance first.
    private static async Task UndoSalesChargesAsync(DbWriteTx tx, string sourceType, Guid sourceId, string reason, CancellationToken ct)
    {
        var titles = new List<(Guid Id, string Code)>();
        {
            var cmd = tx.Sql("""
                select id, code from active_financial_title
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and source_type = $2 and source_id = $3 and status <> 'cancelled'
                order by number for update
                """);
            await using var r = await cmd.ExecuteReaderAsync([tx.TenantId, sourceType, sourceId], cancellationToken: ct);
            while (await r.ReadAsync(ct))
                titles.Add((r.GetGuid(0), r.GetString(1)));
        }

        foreach (var (titleId, titleCode) in titles)
        {
            var instRows = new List<(Guid InstId, bool GeneratesReceivable)>();
            {
                var icmd = tx.Sql("""
                    select i.id, coalesce(pm.generates_receivable, true)
                    from active_financial_installment i
                    left join active_payment_method pm on pm.company_uuid = i.company_uuid and pm.id = i.payment_method_id
                    where (i.tenant_id, i.company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                      and i.title_id = $2
                    order by i.installment_number
                    """);
                await using var r = await icmd.ExecuteReaderAsync([tx.TenantId, titleId], cancellationToken: ct);
                while (await r.ReadAsync(ct))
                    instRows.Add((r.GetGuid(0), r.GetBoolean(1)));
            }

            foreach (var (instId, genRec) in instRows)
            {
                var txs = new List<(Guid Id, Guid AccountId, string Direction, decimal Amount, string Description, Guid? CategoryId, Guid? CostCenterId, Guid? PartnerId, Guid? CashSessionId)>();
                {
                    var tcmd = tx.Sql("""
                        select id, account_id, direction, amount, description, category_id, cost_center_id, partner_id, cash_session_id
                        from financial_transaction
                        where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                          and installment_id = $2 and reversed_at is null and kind in ('settlement', 'fee')
                        order by id for update
                        """);
                    await using var r = await tcmd.ExecuteReaderAsync([tx.TenantId, instId], cancellationToken: ct);
                    while (await r.ReadAsync(ct))
                    {
                        txs.Add((
                            r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetDecimal(3), r.GetString(4),
                            r.IsDBNull(5) ? null : r.GetGuid(5),
                            r.IsDBNull(6) ? null : r.GetGuid(6),
                            r.IsDBNull(7) ? null : r.GetGuid(7),
                            r.IsDBNull(8) ? null : r.GetGuid(8)));
                    }
                }

                if (genRec && txs.Count > 0)
                    throw ProblemException.Conflict("title_has_settlements", $"O título {titleCode} já tem baixas: estorne-as antes de cancelar.");

                foreach (var t in txs)
                {
                    var opposite = t.Direction == FinanceLedgerService.Credit ? FinanceLedgerService.Debit : FinanceLedgerService.Credit;
                    await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                        AccountId: t.AccountId,
                        Direction: opposite,
                        Amount: t.Amount,
                        Kind: "reversal",
                        Description: $"Estorno: {t.Description}",
                        TransactionDate: TodayLocal(),
                        CategoryId: t.CategoryId,
                        CostCenterId: t.CostCenterId,
                        PartnerId: t.PartnerId,
                        InstallmentId: instId,
                        CashSessionId: t.CashSessionId,
                        ReversalOf: t.Id), ct);

                    await tx.Sql("update financial_transaction set reversed_at = $1 where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $2 and deleted_at is null) and id = $3").ExecuteAsync([tx.Now, tx.TenantId, t.Id], ct);
                }
            }

            await tx.Sql("""
                update active_financial_installment
                set status = 'cancelled', updated_at = $1, updated_by = $2
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $3 and deleted_at is null)
                  and title_id = $4
                """).ExecuteAsync([tx.Now, tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId, tx.TenantId, titleId], ct);

            await tx.Sql("""
                update active_financial_title
                set status = 'cancelled', cancelled_at = $1, cancel_reason = $2, updated_at = $1, updated_by = $3
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $4 and deleted_at is null)
                  and id = $5
                """).ExecuteAsync([
                tx.Now,
                reason,
                tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId,
                tx.TenantId,
                titleId
            ], ct);
        }
    }
}
