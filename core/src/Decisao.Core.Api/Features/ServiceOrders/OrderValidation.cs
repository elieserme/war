using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    private static readonly string[] EditableStatuses =
        ["open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts"];

    private sealed partial class ServiceOrderHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            if (existing is not null)
            {
                GenericCrudEngine.RequireEditableStatus(existing, EditableStatuses);
                record.Set("attendantId", existing.GetGuid("attendantId"));
                record.Set("technicianId", existing.GetGuid("technicianId"));
                record.Set("offlineAt", existing.GetInstant("offlineAt"));
            }
            else if (record.Get("number") is null)
            {
                var (num, code) = await tx.NextDocumentNumberAsync("service_order", ct);
                record.Set("number", num);
                record.Set("code", code);
                record.Set("status", "open");
                if (record.GetGuid("attendantId") is null || !caller.Can(ViewAllPermission))
                    record.Set("attendantId", caller.UserId);
                if (record.GetGuid("technicianId") is not null)
                    caller.Require("service_orders.assign");

                record.Set("openedAt", tx.Now);
                if (!record.ProvidedFields.Contains("warrantyDays"))
                {
                    var defWarranty = await LoadDefaultWarrantyDaysAsync(tx, ct);
                    record.Set("warrantyDays", defWarranty);
                }

                if (record.GetInstant("offlineAt") is { } offAt)
                {
                    caller.Require(OfflinePermission);
                    if (offAt > tx.Now)
                    {
                        offAt = tx.Now;
                        record.Set("offlineAt", offAt);
                    }
                    record.Set("openedAt", offAt);
                }

                record.Set("stockReserved", false);
            }

            string? customerName = null;
            var customerActive = false;
            var customerId = record.GetGuid("customerId");
            if (customerId.HasValue)
            {
                var cCmd = tx.Sql("select name, active from active_partner where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and id = $2");
                await using var r = await cCmd.ExecuteReaderAsync([tx.TenantId, customerId.Value], cancellationToken: ct);
                if (await r.ReadAsync(ct))
                {
                    customerName = r.GetString(0);
                    customerActive = r.GetBoolean(1);
                }
            }
            if (!customerActive)
                throw ProblemException.Invalid("customerId", "Cliente não encontrado.");

            if (string.IsNullOrWhiteSpace(record.GetString("contactName")))
                record.Set("contactName", customerName);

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

            if (record.GetGuid("technicianId") is { } techId)
                await RequireActiveMemberAsync(tx, techId, "technicianId", ct);

            if (record.GetGuid("paymentTermId") is { } ptId &&
                !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.PaymentTermSpec, ptId, ct))
                throw ProblemException.Invalid("paymentTermId", "Condição de pagamento não encontrada.");

            await CheckAnswersAsync(tx, record, existing, ct);

            await StockService.CheckItemLotsAsync(tx, record, 1, required: false, ct);

            // Compute product & service item subtotals
            var itemSpec = OrderSpec.Children[1];
            var subProducts = 0m;
            var subServices = 0m;
            for (var i = 0; i < record.Children[1].Count; i++)
            {
                var row = record.Children[1][i];
                row.Set(itemSpec, "line", (short)(i + 1));
                var pid = (Guid)row.Get(itemSpec, "productId")!;
                string pName, pKind;
                decimal salePrice;
                bool active;
                string? svcCode;

                {
                    var pCmd = tx.Sql("select name, kind, sale_price, active, service_code from active_product where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and id = $2");
                    await using var r = await pCmd.ExecuteReaderAsync([tx.TenantId, pid], cancellationToken: ct);
                    if (!await r.ReadAsync(ct))
                        throw ProblemException.Invalid($"items[{i}].productId", "Produto não encontrado ou inativo.");
                    pName = r.GetString(0);
                    pKind = r.GetString(1);
                    salePrice = r.GetDecimal(2);
                    active = r.GetBoolean(3);
                    svcCode = r.IsDBNull(4) ? null : r.GetString(4);
                }

                if (!active)
                    throw ProblemException.Invalid($"items[{i}].productId", "Produto não encontrado ou inativo.");

                if (row.Get(itemSpec, "technicianId") is Guid itemTechId)
                    await RequireActiveMemberAsync(tx, itemTechId, $"items[{i}].technicianId", ct);

                var effKind = pKind == "service" ? "service" : "product";
                row.Set(itemSpec, "kind", effKind);
                row.Set(itemSpec, "serviceCode", effKind == "service" && !string.IsNullOrWhiteSpace(svcCode) ? svcCode : null);
                if (string.IsNullOrWhiteSpace(row.Get(itemSpec, "description") as string))
                    row.Set(itemSpec, "description", pName);

                var qty = (decimal)row.Get(itemSpec, "quantity")!;
                var price = row.Get(itemSpec, "unitPrice") as decimal? ?? salePrice;
                row.Set(itemSpec, "unitPrice", FinanceLedgerService.Scale2(price));

                var gross = FinanceLedgerService.Scale2(qty * price);
                var disc = FinanceLedgerService.Scale2((decimal)(row.Get(itemSpec, "discountAmount") ?? 0m));
                row.Set(itemSpec, "discountAmount", disc);
                if (disc > gross)
                    throw ProblemException.Invalid($"items[{i}].discountAmount", "O desconto não pode ser maior que o valor do item.");

                var lineTotal = FinanceLedgerService.Scale2(gross - disc);
                row.Set(itemSpec, "total", lineTotal);
                row.Set(itemSpec, "unitCost", 0m);
                row.Set(itemSpec, "stockApplied", false);

                if (effKind == "service") subServices += lineTotal;
                else subProducts += lineTotal;
            }

            var genDiscount = record.GetDecimal("discountAmount");
            var other = record.GetDecimal("otherAmount");
            var subtotal = subProducts + subServices;
            if (genDiscount > subtotal)
                throw ProblemException.Invalid("discountAmount", "O desconto não pode ser maior que os itens.");

            record.Set("subtotalProducts", FinanceLedgerService.Scale2(subProducts));
            record.Set("subtotalServices", FinanceLedgerService.Scale2(subServices));
            record.Set("total", FinanceLedgerService.Scale2(subtotal - genDiscount + other));

            if (existing is not null && existing.GetBool("stockReserved"))
            {
                var oldWh = existing.GetGuid("warehouseId")!.Value;
                var newWh = record.GetGuid("warehouseId")!.Value;
                var oldParts = ExtractPartLines(existing, onlyNotApplied: true);
                var newParts = ExtractPartLines(record, onlyNotApplied: true);
                if (oldParts.Length > 0) await StockService.ReleaseAsync(tx, oldWh, oldParts, ct);
                if (newParts.Length > 0) await StockService.ReserveAsync(tx, newWh, newParts, ct);
            }
        }

        private static async Task<int> LoadDefaultWarrantyDaysAsync(DbWriteTx tx, CancellationToken ct)
        {
            var cmd = tx.Sql("select settings::text from public.company where id = $1");
            if (await cmd.ExecuteScalarAsync([tx.TenantId], ct) is string raw && JsonNode.Parse(raw) is JsonObject obj &&
                obj.TryGetPropertyValue("defaultWarrantyDays", out var n) && n is JsonValue jv && jv.TryGetValue<int>(out var days))
            {
                return days;
            }
            return 90;
        }

        public async Task AfterCreateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            await RecordStatusHistoryAsync(tx, record.Id!.Value, null, "open", null, ct);
        }

        public Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            if (record.GetString("status") != "open")
                throw ProblemException.Conflict("invalid_status", "Só uma OS aberta é excluída; cancele as demais.");
            return Task.CompletedTask;
        }
    }
}
