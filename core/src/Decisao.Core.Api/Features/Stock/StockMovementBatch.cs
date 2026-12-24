using Decisao.Core.Api.Infrastructure.Data;
using Npgsql;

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

        await using var batch = new NpgsqlBatch(tx.Connection, tx.Transaction);
        if (_next <= SmallBatchLimit)
        {
            for (var row = 0; row < _next; row++)
            {
                var movement = tx.CreateBatchCommand(InsertMovement + """
                    values (public.core_company($1), $10, $2, $3, $11, $4, $5, $6, $12, $13, $14, $15, $16,
                            $7, $8, $9, $17, clock_timestamp())
                    """);
                BindSource(movement, tx, warehouseId, direction, source);
                movement.Parameters.AddWithValue(_ids[row]);
                movement.Parameters.AddWithValue(_products[row]);
                movement.Parameters.AddWithValue(_quantities[row]);
                movement.Parameters.AddWithValue(_costs[row]);
                movement.Parameters.AddWithValue(_totals[row]);
                movement.Parameters.AddWithValue(_balances[row]);
                movement.Parameters.AddWithValue(_averages[row]);
                movement.Parameters.AddWithValue((object?)_notes[row] ?? DBNull.Value);
                batch.BatchCommands.Add(movement);
            }
            foreach (var balance in balances)
            {
                var change = tx.CreateBatchCommand("""
                    update stock_balance
                    set quantity = $1, average_cost = $2, last_movement_at = $3, updated_at = $3
                    where tenant_id = public.core_tenant($4) and company_uuid = public.core_company($4) and id = $5
                    """);
                change.Parameters.AddWithValue(balance.Quantity);
                change.Parameters.AddWithValue(balance.AverageCost);
                change.Parameters.AddWithValue(tx.Now);
                change.Parameters.AddWithValue(tx.TenantId);
                change.Parameters.AddWithValue(balance.Id);
                batch.BatchCommands.Add(change);
            }

            if (await batch.ExecuteNonQueryAsync(ct) != _next + balances.Count)
                throw new InvalidOperationException("Unexpected number of stock movements or updated balances.");
            return;
        }

        var insert = tx.CreateBatchCommand(InsertMovement + """
            select public.core_company($1), m.id, $2, $3, m.product_id, $4, $5, $6,
                   m.quantity, m.unit_cost, m.total_cost, m.balance_after, m.average_cost_after,
                   $7, $8, $9, m.notes, clock_timestamp()
            from unnest($10::uuid[], $11::uuid[], $12::numeric[], $13::numeric[], $14::numeric[],
                        $15::numeric[], $16::numeric[], $17::text[]) with ordinality
                 as m(id, product_id, quantity, unit_cost, total_cost, balance_after, average_cost_after, notes, position)
            order by m.position
            """);
        BindSource(insert, tx, warehouseId, direction, source);
        insert.Parameters.AddWithValue(_ids);
        insert.Parameters.AddWithValue(_products);
        insert.Parameters.AddWithValue(_quantities);
        insert.Parameters.AddWithValue(_costs);
        insert.Parameters.AddWithValue(_totals);
        insert.Parameters.AddWithValue(_balances);
        insert.Parameters.AddWithValue(_averages);
        insert.Parameters.AddWithValue(_notes);
        batch.BatchCommands.Add(insert);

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

        var update = tx.CreateBatchCommand("""
            update stock_balance as b
            set quantity = v.quantity, average_cost = v.average_cost, last_movement_at = $1, updated_at = $1
            from unnest($2::uuid[], $3::numeric[], $4::numeric[]) as v(id, quantity, average_cost)
            where b.tenant_id = public.core_tenant($5) and b.company_uuid = public.core_company($5) and b.id = v.id
            """);
        update.Parameters.AddWithValue(tx.Now);
        update.Parameters.AddWithValue(ids);
        update.Parameters.AddWithValue(quantities);
        update.Parameters.AddWithValue(averages);
        update.Parameters.AddWithValue(tx.TenantId);
        batch.BatchCommands.Add(update);

        await batch.ExecuteNonQueryAsync(ct);
        if (insert.RecordsAffected != _next || update.RecordsAffected != balances.Count)
            throw new InvalidOperationException("Unexpected number of stock movements or updated balances.");
    }

    private const string InsertMovement = """
            insert into stock_movement (company_uuid, id, created_at, created_by, product_id, warehouse_id, direction, reason,
                quantity, unit_cost, total_cost, balance_after, average_cost_after, source_type, source_id, reversal_of,
                notes, occurred_at)
            """ + " ";

    private static void BindSource(NpgsqlBatchCommand insert, DbWriteTx tx, Guid warehouseId,
        string direction, StockMoveSource source)
    {
        insert.Parameters.AddWithValue(tx.TenantId);
        insert.Parameters.AddWithValue(tx.Now);
        insert.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
        insert.Parameters.AddWithValue(warehouseId);
        insert.Parameters.AddWithValue(direction);
        insert.Parameters.AddWithValue(source.Reason);
        insert.Parameters.AddWithValue((object?)source.SourceType ?? DBNull.Value);
        insert.Parameters.AddWithValue((object?)source.SourceId ?? DBNull.Value);
        insert.Parameters.AddWithValue((object?)source.ReversalOf ?? DBNull.Value);
    }
}
