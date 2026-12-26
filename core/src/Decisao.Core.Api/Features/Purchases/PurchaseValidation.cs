using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Purchases;

public static partial class PurchasesEndpoints
{
    private static async Task RequireActiveSupplierAsync(DbWriteTx tx, Guid? supplierId, CancellationToken ct)
    {
        if (supplierId is null) throw ProblemException.Invalid("supplierId", "Fornecedor não encontrado.");
        var partner = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, tx.TenantId, PartnersEndpoints.PartnerSpec, supplierId.Value, false, ct);
        if (partner is null) throw ProblemException.Invalid("supplierId", "Fornecedor não encontrado.");
        if (!partner.GetBool("isSupplier") || !partner.GetBool("active"))
            throw ProblemException.Invalid("supplierId", "O parceiro não é um fornecedor ativo.");
    }

    private static async Task ComputeTotalsAndNamesAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, ChildSpec itemSpec, string orderField, CancellationToken ct)
    {
        if (record.Children[0].Count == 0)
            throw ProblemException.Invalid("items", "não deve estar vazio");
        if (record.Children[0].Count > 500)
            throw ProblemException.Invalid("items", "Máximo de 500 itens.");

        var productIds = record.Children[0].Select(row => (Guid)row.Get(itemSpec, "productId")!).Distinct().ToArray();
        var names = new Dictionary<Guid, string>(productIds.Length);
        var products = tx.Sql("""
            select id, name from active_product
            where tenant_id = $1 and company_uuid = $2 and id = any($3)
              and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
            """);
        await using (var reader = await products.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, productIds], cancellationToken: ct))
        {
            while (await reader.ReadAsync(ct))
                names.Add(reader.GetGuid(0), reader.GetString(1));
        }

        var subtotal = 0m;
        var discount = 0m;

        for (var i = 0; i < record.Children[0].Count; i++)
        {
            var row = record.Children[0][i];
            row.Set(itemSpec, orderField, (short)(i + 1));

            var pid = (Guid)row.Get(itemSpec, "productId")!;
            if (!names.TryGetValue(pid, out var name))
                throw ProblemException.Invalid($"items[{i}].productId", "Produto não encontrado.");
            if (string.IsNullOrWhiteSpace(row.Get(itemSpec, "description") as string))
                row.Set(itemSpec, "description", name);

            var qty = (decimal)row.Get(itemSpec, "quantity")!;
            var cost = (decimal)row.Get(itemSpec, "unitCost")!;
            var itemDisc = (decimal)(row.Get(itemSpec, "discountAmount") ?? 0m);
            var gross = FinanceLedgerService.Scale2(qty * cost);
            if (itemDisc > gross)
                throw ProblemException.Invalid($"items[{i}].discountAmount", "O desconto não pode ser maior que o valor do item.");

            row.Set(itemSpec, "total", FinanceLedgerService.Scale2(gross - itemDisc));
            subtotal += gross;
            discount += itemDisc;
        }

        var freight = record.GetDecimal("freightAmount");
        var other = record.GetDecimal("otherCosts");
        record.Set("subtotal", FinanceLedgerService.Scale2(subtotal));
        record.Set("discountAmount", FinanceLedgerService.Scale2(discount));
        record.Set("total", FinanceLedgerService.Scale2(subtotal - discount + freight + other));
    }
}
