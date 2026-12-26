using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Stock;

public static partial class StockService
{
    private sealed class LotRow
    {
        public Guid Id { get; init; }
        public Guid ProductId { get; init; }
        public string Kind { get; init; } = string.Empty;
        public string Code { get; init; } = string.Empty;
        public DateOnly? Expiration { get; set; }
    }

    private static async Task<Dictionary<(Guid ProductId, string Code), LotRow>> ResolveLotsAsync(
        DbWriteTx tx, string direction, IReadOnlyList<LotMovement> work, bool allowNegative, CancellationToken ct)
    {
        var reqProducts = new List<Guid>();
        var reqCodes = new List<string>();
        foreach (var movement in work)
        {
            foreach (var item in movement.Lots)
            {
                reqProducts.Add(movement.Product.Id);
                reqCodes.Add(item.Code);
            }
        }

        var found = new Dictionary<(Guid ProductId, string Code), LotRow>();
        {
            var findCmd = tx.Sql("""
                select l.id, l.product_id, l.kind, l.code, l.expiration_date
                from stock_lot l
                join unnest($2::uuid[], $3::text[]) as k(product_id, code)
                  on l.product_id = k.product_id and l.code = k.code
                where (l.tenant_id, l.company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                """);
            await using var r = await findCmd.ExecuteReaderAsync([tx.TenantId, reqProducts.ToArray(), reqCodes.ToArray()], cancellationToken: ct);
            while (await r.ReadAsync(ct))
            {
                var row = new LotRow
                {
                    Id = r.GetGuid(0),
                    ProductId = r.GetGuid(1),
                    Kind = r.GetString(2),
                    Code = r.GetString(3),
                    Expiration = r.IsDBNull(4) ? null : r.GetFieldValue<DateOnly>(4)
                };
                found[(row.ProductId, row.Code)] = row;
            }
        }

        var upsertBatch = new PgWriteBatch(tx);
        foreach (var movement in work)
        {
            for (var i = 0; i < movement.Lots.Count; i++)
            {
                var item = movement.Lots[i];
                var key = (movement.Product.Id, item.Code);
                var path = $"items[{movement.Index}].lots[{i}]";
                if (!found.TryGetValue(key, out var lot))
                {
                    if (direction == DirectionOut && !allowNegative)
                        throw ProblemException.Invalid(path + ".code", $"{movement.Product.Sku}: {NounOf(movement.Product.Tracking)} {item.Code} não existe.");

                    lot = new LotRow
                    {
                        Id = Guid.CreateVersion7(),
                        ProductId = movement.Product.Id,
                        Kind = movement.Product.Tracking,
                        Code = item.Code,
                        Expiration = item.Expiration
                    };
                    found[key] = lot;

                    upsertBatch.Add("""
                        insert into stock_lot (company_uuid, id, product_id, kind, code, expiration_date, manufacturing_date, created_at, created_by, updated_at)
                        values (public.core_company($1), $2, $3, $4, $5, $6, $7, $8, $9, $8)
                        """, [
                        tx.TenantId,
                        lot.Id,
                        lot.ProductId,
                        lot.Kind,
                        lot.Code,
                        item.Expiration.HasValue ? (object)item.Expiration.Value : DBNull.Value,
                        item.Manufacturing.HasValue ? (object)item.Manufacturing.Value : DBNull.Value,
                        tx.Now,
                        tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId
                    ]);
                    continue;
                }

                if (direction != DirectionIn || (!item.Expiration.HasValue && !item.Manufacturing.HasValue))
                    continue;

                if (item.Expiration.HasValue && lot.Expiration.HasValue && lot.Expiration.Value != item.Expiration.Value)
                    throw ProblemException.Invalid(path + ".expirationDate", $"O lote {item.Code} já tem a validade {lot.Expiration.Value:dd/MM/yyyy}.");

                if (item.Expiration.HasValue && !lot.Expiration.HasValue)
                    lot.Expiration = item.Expiration;

                upsertBatch.Add("""
                    update stock_lot
                    set expiration_date = coalesce(expiration_date, $3),
                        manufacturing_date = coalesce(manufacturing_date, $4),
                        updated_at = $5
                    where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                      and id = $2
                    """, [
                    tx.TenantId,
                    lot.Id,
                    item.Expiration.HasValue ? (object)item.Expiration.Value : DBNull.Value,
                    item.Manufacturing.HasValue ? (object)item.Manufacturing.Value : DBNull.Value,
                    tx.Now
                ]);
            }
        }
        if (upsertBatch.Count > 0)
            await upsertBatch.ExecuteAsync(ct);
        return found;
    }
}
