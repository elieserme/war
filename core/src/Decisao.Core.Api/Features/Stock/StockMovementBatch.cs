using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.Stock;

internal sealed class StockMovementBatch(int count)
{
    // The Native AOT benchmark showed a regression at ten movements with unnest.
    private const int SmallBatchLimit = 10;

    private readonly Guid[] _ids = new Guid[count];
    private readonly Guid[] _products = new Guid[count];
    private readonly decimal[] _quantities = new decimal[count];
    private readonly decimal[] _costs = new decimal[count];
    private readonly decimal[] _totals = new decimal[count];
    private readonly decimal[] _balances = new decimal[count];
    private readonly decimal[] _averages = new decimal[count];
    private readonly string?[] _notes = new string?[count];
    private int _next;

    public void Add(Guid id, StockBalanceRow balance, decimal quantity, decimal unitCost, string? notes)
    {
        // A product can appear more than once. Each movement needs its own intermediate balance.
        var index = _next++;
        _ids[index] = id;
        _products[index] = balance.ProductId;
        _quantities[index] = quantity;
        _costs[index] = unitCost;
        _totals[index] = StockService.Scale(quantity * unitCost, 2);
        _balances[index] = balance.Quantity;
        _averages[index] = balance.AverageCost;
        _notes[index] = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
    }

    public async Task WriteAsync(DbWriteTx tx, Guid warehouseId, string direction, StockMoveSource source,
        ICollection<StockBalanceRow> balances, CancellationToken ct)
    {
        if (_next != _ids.Length)
            throw new InvalidOperationException("Incomplete stock movement batch.");

        var batch = new PgWriteBatch(tx);
        object?[] origin = [
            tx.TenantId, tx.Now, tx.ActorId == Guid.Empty ? null : tx.ActorId, warehouseId, direction,
            source.Reason, source.SourceType, source.SourceId, source.ReversalOf
        ];
        if (_next <= SmallBatchLimit)
        {
            for (var row = 0; row < _next; row++)
            {
                batch.Add(InsertMovement + """
                    values (public.core_company($1), $10, $2, $3, $11, $4, $5, $6, $12, $13, $14, $15, $16,
                            $7, $8, $9, $17, clock_timestamp())
                    """, [
                    .. origin,
                    _ids[row],
                    _products[row],
                    _quantities[row],
                    _costs[row],
                    _totals[row],
                    _balances[row],
                    _averages[row],
                    _notes[row]
                ]);
            }
            foreach (var balance in balances)
            {
                batch.Add("""
                    update stock_balance
                    set quantity = $1, average_cost = $2, last_movement_at = $3, updated_at = $3
                    where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $4 and deleted_at is null)
                      and id = $5
                    """, [balance.Quantity, balance.AverageCost, tx.Now, tx.TenantId, balance.Id]);
            }

            if (await batch.ExecuteAsync(ct) != _next + balances.Count)
                throw new InvalidOperationException("Unexpected number of stock movements or updated balances.");
            return;
        }

        batch.Add(InsertMovement + """
            select (select public.core_company($1)), m.id, $2, $3, m.product_id, $4, $5, $6,
                   m.quantity, m.unit_cost, m.total_cost, m.balance_after, m.average_cost_after,
                   $7, $8, $9, m.notes, clock_timestamp()
            from unnest($10::uuid[], $11::uuid[], $12::numeric[], $13::numeric[], $14::numeric[],
                        $15::numeric[], $16::numeric[], $17::text[]) with ordinality
                 as m(id, product_id, quantity, unit_cost, total_cost, balance_after, average_cost_after, notes, position)
            order by m.position
            """, [.. origin, _ids, _products, _quantities, _costs, _totals, _balances, _averages, _notes]);

        var ids = new Guid[balances.Count];
        var quantities = new decimal[balances.Count];
        var averages = new decimal[balances.Count];
        var i = 0;
        foreach (var balance in balances)
        {
            ids[i] = balance.Id;
            quantities[i] = balance.Quantity;
            averages[i++] = balance.AverageCost;
        }

        batch.Add("""
            update stock_balance as b
            set quantity = v.quantity, average_cost = v.average_cost, last_movement_at = $1, updated_at = $1
            from unnest($2::uuid[], $3::numeric[], $4::numeric[]) as v(id, quantity, average_cost)
            where (b.tenant_id, b.company_uuid) = (select tenant_id, company_uuid from public.company where id = $5 and deleted_at is null)
              and b.id = v.id
            """, [tx.Now, ids, quantities, averages, tx.TenantId]);

        // Each input inserts one movement and each unique balance ID updates at most one row.
        if (await batch.ExecuteAsync(ct) != _next + balances.Count)
            throw new InvalidOperationException("Unexpected number of stock movements or updated balances.");
    }

    private const string InsertMovement = """
            insert into stock_movement (company_uuid, id, created_at, created_by, product_id, warehouse_id, direction, reason,
                quantity, unit_cost, total_cost, balance_after, average_cost_after, source_type, source_id, reversal_of,
                notes, occurred_at)
            """ + " ";

}
