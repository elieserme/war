using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Finance;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.FinancialTransfers;

/// <summary>Transfers between accounts (04 §10): creating one posts the debit and the credit; deleting it reverses both</summary>
public sealed class FinancialTransferResource : CrudResource<FinancialTransfer, FinancialTransferRequest, FinancialTransferResponse>
{
    public override string Route => "/v1/financial-transfers";
    public override string Entity => "FinancialTransfer";
    public override string Permission => "financial_transfers";
    public override IReadOnlyList<string> Search => ["description"];

    protected override IEnumerable<ResourceField<FinancialTransfer>> ListFields =>
    [
        ResourceField<FinancialTransfer>.Of("fromAccountId", e => e.FromAccountId),
        ResourceField<FinancialTransfer>.Of("toAccountId", e => e.ToAccountId),
        ResourceField<FinancialTransfer>.Of("amount", e => e.Amount),
        ResourceField<FinancialTransfer>.Of("transferDate", e => e.TransferDate),
        ResourceField<FinancialTransfer>.Of("description", e => e.Description),
    ];

    public override FinancialTransferResponse ToResponse(FinancialTransfer e) =>
        new(e.Id, e.FromAccountId, e.ToAccountId, e.Amount, e.TransferDate, e.Description);

    public override void Apply(FinancialTransferRequest r, FinancialTransfer e, CrudContext context)
    {
        e.FromAccountId = r.FromAccountId!.Value;
        e.ToAccountId = r.ToAccountId!.Value;
        e.Amount = Ledger.Round(r.Amount!.Value);
        e.TransferDate = r.TransferDate ?? Clock.Today();
        e.Description = r.Description;
    }

    public override async Task Validate(CrudContext context, FinancialTransfer record, FinancialTransfer? existing)
    {
        if (existing is not null)
        {
            throw Problem.Conflict("immutable", "Uma transferência não é alterada: exclua-a e faça outra.").ToException();
        }
        var ledger = context.Services.GetRequiredService<Ledger>();
        await ledger.RequireAccount(record.FromAccountId, "fromAccountId");
        await ledger.RequireAccount(record.ToAccountId, "toAccountId");
        if (record.FromAccountId == record.ToAccountId)
        {
            throw Problem.Invalid("toAccountId", "O destino deve ser outra conta.").ToException();
        }
        if (record.TransferDate > Clock.Today())
        {
            throw Problem.Invalid("transferDate", "A data não pode ser futura.").ToException();
        }
    }

    public override async Task AfterCreate(CrudContext context, FinancialTransfer record)
    {
        var ledger = context.Services.GetRequiredService<Ledger>();
        var description = string.IsNullOrWhiteSpace(record.Description) ? "Transferência" : record.Description.Trim();
        foreach (var (account, direction) in new[] { (record.FromAccountId, Ledger.Debit), (record.ToAccountId, Ledger.Credit) })
        {
            var t = Ledger.NewTransaction(account, direction, record.Amount, "transfer", description);
            t.TransactionDate = record.TransferDate;
            t.TransferId = record.Id;
            await ledger.Post(t);
        }
    }

    public override async Task BeforeDelete(CrudContext context, FinancialTransfer record)
    {
        var ledger = context.Services.GetRequiredService<Ledger>();
        var ids = await context.Db.FinancialTransactions
            .Where(t => t.TransferId == record.Id && t.Kind == "transfer" && t.ReversedAt == null)
            .OrderBy(t => t.Id).Select(t => t.Id).ToListAsync();
        foreach (var id in ids)
        {
            if (await ledger.LockTransaction(id) is { } original)
            {
                await ledger.Reverse(original, "");
            }
        }
    }
}
