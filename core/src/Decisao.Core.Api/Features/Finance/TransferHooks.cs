using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Finance;

public static partial class FinanceEndpoints
{
    private sealed class TransferHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            if (existing is not null)
                throw ProblemException.Conflict("immutable", "Transferências financeiras não podem ser editadas após criadas.");

            var fromId = record.GetGuid("fromAccountId");
            var toId = record.GetGuid("toAccountId");
            if (fromId == toId)
                throw ProblemException.Invalid("toAccountId", "A conta de destino deve ser diferente da origem.");
            if (fromId is null || !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.FinancialAccountSpec, fromId.Value, ct))
                throw ProblemException.Invalid("fromAccountId", "Conta de origem não encontrada.");
            if (toId is null || !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.FinancialAccountSpec, toId.Value, ct))
                throw ProblemException.Invalid("toAccountId", "Conta de destino não encontrada.");

            if (string.IsNullOrWhiteSpace(record.GetString("description")))
                record.Set("description", "Transferência entre contas");
        }

        public async Task AfterCreateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            var fromId = record.GetGuid("fromAccountId")!.Value;
            var toId = record.GetGuid("toAccountId")!.Value;
            var amount = record.GetDecimal("amount");
            var date = record.Get("transferDate") as DateOnly? ?? TodayLocal();
            var desc = record.GetString("description") ?? "Transferência entre contas";

            await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                fromId, FinanceLedgerService.Debit, amount, "transfer", desc, date, TransferId: record.Id), ct);
            await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                toId, FinanceLedgerService.Credit, amount, "transfer", desc, date, TransferId: record.Id), ct);
        }

        public async Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            var txs = new List<(Guid Id, Guid AccountId, string Direction, decimal Amount, string Description)>();
            {
                var cmd = tx.Sql("""
                    select id, account_id, direction, amount, description
                    from financial_transaction
                    where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                      and transfer_id = $2 and reversed_at is null and reversal_of is null
                    order by id for update
                    """);
                await using var r = await cmd.ExecuteReaderAsync([tx.TenantId, record.Id!.Value], cancellationToken: ct);
                while (await r.ReadAsync(ct))
                    txs.Add((r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetDecimal(3), r.GetString(4)));
            }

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
                    TransferId: record.Id,
                    ReversalOf: t.Id), ct);

                await tx.Sql("update financial_transaction set reversed_at = $1 where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $2 and deleted_at is null) and id = $3").ExecuteAsync([tx.Now, tx.TenantId, t.Id], ct);
            }
        }
    }
}
