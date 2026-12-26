using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Sales;

public static partial class SalesEndpoints
{
    private sealed class SalesOrderHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            var companySettings = await CompanyParityEndpoints.LoadSettingsAsync(tx.Connection, tx.Transaction, caller.CompanyId, ct);

            if (existing is not null)
            {
                GenericCrudEngine.RequireEditableStatus(existing, "draft", "quote", "confirmed");
                record.Set("status", existing.GetString("status"));
                record.Set("offlineAt", existing.GetInstant("offlineAt"));
                record.Set("approvedDiscountBy", existing.GetGuid("approvedDiscountBy"));
            }
            else if (record.Get("number") is null)
            {
                var status = record.GetString("status") ?? "draft";
                if (status is not ("draft" or "quote")) status = "draft";
                record.Set("status", status);

                if (record.GetInstant("offlineAt") is { } offAt)
                {
                    caller.Require("sales.offline");
                    if (offAt > tx.Now)
                    {
                        offAt = tx.Now;
                        record.Set("offlineAt", offAt);
                    }
                    if (!record.ProvidedFields.Contains("issueDate"))
                        record.Set("issueDate", DateOnly.FromDateTime(offAt.AddHours(-3).DateTime));
                }

                if (status == "quote" && record.Get("validUntil") is null)
                {
                    var issue = record.Get("issueDate") as DateOnly? ?? TodayLocal();
                    record.Set("validUntil", issue.AddDays(companySettings.QuoteValidityDays));
                }
            }

            if (record.GetGuid("sellerId") is null)
                record.Set("sellerId", caller.UserId);

            if (record.GetGuid("customerId") is { } custId)
            {
                var pCmd = tx.Sql("select name, document, active from active_partner where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and id = $2");
                await using var r = await pCmd.ExecuteReaderAsync([tx.TenantId, custId], cancellationToken: ct);
                if (!await r.ReadAsync(ct) || !r.GetBoolean(2))
                    throw ProblemException.Invalid("customerId", "Cliente não encontrado.");
                if (string.IsNullOrWhiteSpace(record.GetString("customerName")))
                    record.Set("customerName", r.GetString(0));
                if (string.IsNullOrWhiteSpace(record.GetString("customerDocument")) && !r.IsDBNull(1))
                    record.Set("customerDocument", r.GetString(1));
            }

            var storeId = record.GetGuid("storeId")!.Value;
            if (!await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.StoreSpec, storeId, ct))
                throw ProblemException.Invalid("storeId", "Loja não encontrada.");

            var whId = record.GetGuid("warehouseId");
            if (whId is null)
            {
                var defCmd = tx.Sql("select id from active_warehouse where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and store_id = $2 and is_default order by id limit 1");
                if (await defCmd.ExecuteScalarAsync([tx.TenantId, storeId], ct) is not Guid defWh)
                    throw ProblemException.Invalid("warehouseId", "A loja não tem depósito padrão.");
                record.Set("warehouseId", defWh);
            }
            else
            {
                await StockService.RequireWarehouseAsync(tx, whId, "warehouseId", ct);
            }

            if (record.Children[0].Count == 0)
                throw ProblemException.Invalid("items", "não deve estar vazio");
            if (record.Children[0].Count > 500)
                throw ProblemException.Invalid("items", "Máximo de 500 itens.");

            var (products, stock) = await LoadSaleProductsAsync(tx, caller, record.Children[0], ct);
            var discountPercent = PriceOrder(record, existing, products);
            CheckDiscountApproval(record, caller, discountPercent, companySettings.MaxDiscountPercentWithoutApproval);

            var completeNow = record.RawBody?["complete"] is JsonValue cv && cv.TryGetValue<bool>(out var cb) && cb;
            StockService.CheckItemLots(record, 0, completeNow, stock);
            if (existing is null && record.Get("number") is null)
            {
                // The sequence row stays locked until commit. Validate independent inputs first.
                var (num, code) = await tx.NextDocumentNumberAsync("sales_order", ct);
                record.Set("number", num);
                record.Set("code", code);
            }

            if (completeNow && existing is null)
            {
                // Stock movements determine unit costs. Insert these lines only when completing the sale.
                record.Preloaded = new ValidatedSale(companySettings, stock, record.Children[0]);
                record.Children[0] = [];
            }

            // Rebalance stock reservations on PUT of a confirmed order
            if (existing is not null && existing.GetString("status") == "confirmed")
            {
                var oldWh = existing.GetGuid("warehouseId")!.Value;
                var newWh = record.GetGuid("warehouseId")!.Value;
                await StockService.ReleaseAsync(tx, oldWh, ExtractStockLines(existing), ct);
                await StockService.ReserveAsync(tx, newWh, ExtractStockLines(record), ct);
            }
        }

        public async Task AfterCreateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            if (record.Preloaded is not ValidatedSale sale) return;

            caller.Require("sales.complete");
            var existing = record.Clone();
            record.Children[0] = sale.PendingItems;
            await CompleteOrderInTxAsync(tx, caller, existing, record, existing.GetString("status") ?? "draft", ct);
        }

        public void Scope(CallerContext caller, SqlQueryBuilder where)
        {
            if (!caller.Can("sales.view_all"))
                where.Push(" and seller_id = ").Bind(caller.UserId);
        }

        public bool CanSee(CallerContext caller, CrudRecord record) =>
            caller.Can("sales.view_all") || record.GetGuid("sellerId") == caller.UserId;

        public Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            GenericCrudEngine.RequireEditableStatus(record, "draft", "quote", "confirmed");
            return Task.CompletedTask;
        }

        public void Filter(IQueryCollection query, SqlQueryBuilder where, ITenantContext caller)
        {
            var fromRaw = query["dateFrom"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(fromRaw))
            {
                if (!DateOnly.TryParseExact(fromRaw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                    throw ProblemException.BadRequest("Valor inválido no filtro 'dateFrom'.");
                where.Push(" and issue_date >= ").Bind(d);
            }

            var toRaw = query["dateTo"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(toRaw))
            {
                if (!DateOnly.TryParseExact(toRaw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                    throw ProblemException.BadRequest("Valor inválido no filtro 'dateTo'.");
                where.Push(" and issue_date <= ").Bind(d);
            }
        }
    }
}
