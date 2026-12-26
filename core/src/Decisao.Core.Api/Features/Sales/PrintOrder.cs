using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Contracts;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Sales;

public static partial class SalesEndpoints
{
    private static async Task<IResult> PrintOrderAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "sales.read", ct);

        var payload = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var order = await GenericCrudEngine.FindRecordAsync(conn, null, caller.CompanyId, OrderSpec, id, false, token)
                ?? throw ProblemException.NotFound();

            caller.RequireStoreAccess(order.GetGuid("storeId"));
            if (!OrderSpec.Hooks.CanSee(caller, order))
                throw ProblemException.NotFound();

            var company = await ContractsEndpoints.LoadCompanyAsync(conn, caller, token);
            var store = await ContractsEndpoints.LoadStoreAsync(conn, caller, order.GetGuid("storeId"), token);

            var customerId = order.GetGuid("customerId");
            var partner = await ContractsEndpoints.LoadPartnerAsync(conn, caller, customerId, token);

            var cName = order.GetString("customerName");
            var cDoc = order.GetString("customerDocument");
            var customer = new JsonObject
            {
                ["name"] = string.IsNullOrWhiteSpace(cName) ? "Consumidor final" : cName,
                ["document"] = string.IsNullOrWhiteSpace(cDoc) ? null : cDoc,
                ["email"] = partner?.Email,
                ["phone"] = partner?.Phone,
                ["address"] = null
            };

            var paySpec = OrderSpec.Children[1];
            var pmIds = order.Children[1].Select(p => (Guid)p.Get(paySpec, "paymentMethodId")!).Distinct().ToArray();
            var (pmNames, nfceObj) = await LoadReceiptDetailsAsync(conn, caller, id, pmIds, token);

            var paymentsArr = new JsonArray();
            var methodSummaries = new List<string>();
            foreach (var p in order.Children[1])
            {
                var pmId = (Guid)p.Get(paySpec, "paymentMethodId")!;
                var pmName = pmNames.GetValueOrDefault(pmId, string.Empty);
                var amt = (decimal)(p.Get(paySpec, "amount") ?? 0m);
                var inst = (short)(p.Get(paySpec, "installments") ?? (short)1);
                var rec = p.Get(paySpec, "receivedAmount") as decimal?;
                paymentsArr.Add((JsonNode)new JsonObject
                {
                    ["method"] = pmName,
                    ["amount"] = FinanceLedgerService.Scale2(amt).ToString("F2", CultureInfo.InvariantCulture),
                    ["installments"] = inst,
                    ["receivedAmount"] = FinanceLedgerService.Scale2(rec ?? amt).ToString("F2", CultureInfo.InvariantCulture)
                });
                var mLabel = inst > 1 ? $"{pmName} em {inst}x" : pmName;
                methodSummaries.Add($"{mLabel.Trim()}: {ContractsEndpoints.FormatMoneyPtBr(amt)}");
            }

            var itemSpec = OrderSpec.Children[0];
            var itemDescList = new List<string>(order.Children[0].Count);
            foreach (var row in order.Children[0])
            {
                var qty = (decimal)(row.Get(itemSpec, "quantity") ?? 0m);
                var qtyStr = qty.ToString("0.####", CultureInfo.InvariantCulture).Replace(".", ",", StringComparison.Ordinal);
                var unit = row.Get(itemSpec, "unitCode") as string ?? string.Empty;
                var desc = row.Get(itemSpec, "description") as string ?? string.Empty;
                itemDescList.Add(string.Join(" ", new[] { qtyStr, unit, desc }.Where(s => !string.IsNullOrWhiteSpace(s))));
            }

            var total = order.GetDecimal("total");
            var totalInWords = InWords.Of(total);
            var extraValues = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["venda.numero"] = order.GetString("code") ?? string.Empty,
                ["venda.data"] = order.Get("issueDate") is DateOnly idate ? idate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : string.Empty,
                ["venda.entrega"] = order.Get("deliveryDate") is DateOnly ddate ? ddate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : string.Empty,
                ["venda.itens"] = string.Join("; ", itemDescList),
                ["venda.pagamento"] = string.Join("; ", methodSummaries),
                ["venda.total"] = ContractsEndpoints.FormatMoneyPtBr(total),
                ["venda.total_extenso"] = totalInWords
            };
            if (!string.IsNullOrWhiteSpace(cName))
                extraValues["cliente.nome"] = cName;
            else if (customerId is null)
                extraValues["cliente.nome"] = "Consumidor final";
            if (!string.IsNullOrWhiteSpace(cDoc))
                extraValues["cliente.documento"] = ContractsEndpoints.FormatDocument(cDoc);

            var contract = await ContractsEndpoints.BuildPrintContractAsync(
                conn, caller, ContractsEndpoints.KindSale, company, store, partner, extraValues, token);

            return new JsonObject
            {
                ["company"] = company?.ToJson(),
                ["store"] = store?.ToJson(),
                ["customer"] = customer,
                ["order"] = GenericCrudEngine.PresentRecord(caller, order, ctx.RequestServices),
                ["payments"] = paymentsArr,
                ["totalInWords"] = totalInWords,
                ["contract"] = contract,
                ["nfce"] = nfceObj
            };
        }, ct);

        return Results.Text(payload.ToJsonString(), "application/json");
    }

    private static async Task<(Dictionary<Guid, string> Names, JsonObject? Nfce)> LoadReceiptDetailsAsync(
        Npgsql.NpgsqlConnection conn, CallerContext caller, Guid id, Guid[] pmIds, CancellationToken token)
    {
        var batch = new PgReadBatch(conn);
        if (pmIds.Length > 0)
            batch.Add("""
                select id, name from active_payment_method
                where tenant_id = $1 and company_uuid = $2 and id = any($3)
                  and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                """, [caller.TenantId, caller.CompanyUuid, pmIds]);

        batch.Add("""
            select series, number, access_key, qr_code, consult_url, environment, authorized_at, contingency is not null
            from fiscal_document
            where tenant_id = $1 and company_uuid = $2
              and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
              and source_type = 'sales_order' and source_id = $3
              and kind = 'nfce' and status = 'authorized'
            order by created_at desc limit 1
            """, [caller.TenantId, caller.CompanyUuid, id]);

        var names = new Dictionary<Guid, string>(pmIds.Length);
        await using var r = await batch.ExecuteReaderAsync(token);
        if (pmIds.Length > 0)
        {
            while (await r.ReadAsync(token))
                names[r.GetGuid(0)] = r.GetString(1);
            await r.NextResultAsync(token);
        }

        if (!await r.ReadAsync(token))
            return (names, null);

        return (names, new JsonObject
        {
            ["series"] = r.IsDBNull(0) ? null : r.GetString(0),
            ["number"] = r.IsDBNull(1) ? null : r.GetString(1),
            ["accessKey"] = r.IsDBNull(2) ? null : r.GetString(2),
            ["qrCode"] = r.IsDBNull(3) ? null : r.GetString(3),
            ["consultUrl"] = r.IsDBNull(4) ? null : r.GetString(4),
            ["environment"] = r.GetString(5),
            ["authorizedAt"] = r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
            ["contingency"] = r.GetBoolean(7)
        });
    }
}
