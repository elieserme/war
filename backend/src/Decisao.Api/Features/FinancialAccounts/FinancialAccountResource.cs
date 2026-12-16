using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Finance;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.FinancialAccounts;

/// <summary>The accounts of the company (04 §10): the current balance follows the entries, the statement is its history</summary>
public sealed class FinancialAccountResource : CrudResource<FinancialAccount, FinancialAccountRequest, FinancialAccountResponse>
{
    public override string Route => "/v1/financial-accounts";
    public override string Entity => "FinancialAccount";
    public override string Permission => "financial_accounts";
    public override IReadOnlyList<string> Search => ["name", "bankName"];

    protected override IEnumerable<ResourceField<FinancialAccount>> ListFields =>
    [
        ResourceField<FinancialAccount>.Of("name", e => e.Name),
        ResourceField<FinancialAccount>.Of("kind", e => e.Kind),
        ResourceField<FinancialAccount>.Of("storeId", e => e.StoreId),
        ResourceField<FinancialAccount>.Of("bankCode", e => e.BankCode),
        ResourceField<FinancialAccount>.Of("bankName", e => e.BankName),
        ResourceField<FinancialAccount>.Of("agency", e => e.Agency),
        ResourceField<FinancialAccount>.Of("accountNumber", e => e.AccountNumber),
        ResourceField<FinancialAccount>.Of("pixKey", e => e.PixKey),
        ResourceField<FinancialAccount>.Of("openingBalance", e => e.OpeningBalance),
        ResourceField<FinancialAccount>.Of("openingDate", e => e.OpeningDate),
        ResourceField<FinancialAccount>.Of("currentBalance", e => e.CurrentBalance),
        ResourceField<FinancialAccount>.Of("color", e => e.Color),
        ResourceField<FinancialAccount>.Of("active", e => e.Active),
    ];

    public override FinancialAccountResponse ToResponse(FinancialAccount e) => new(e.Id, e.Name, e.Kind, e.StoreId, e.BankCode,
        e.BankName, e.Agency, e.AccountNumber, e.PixKey, e.OpeningBalance, e.OpeningDate, e.CurrentBalance, e.Color, e.Active);

    public override void Apply(FinancialAccountRequest r, FinancialAccount e, CrudContext context)
    {
        e.Name = r.Name!;
        e.Kind = r.Kind!;
        e.StoreId = r.StoreId;
        e.BankCode = r.BankCode;
        e.BankName = r.BankName;
        e.Agency = r.Agency;
        e.AccountNumber = r.AccountNumber;
        e.PixKey = r.PixKey;
        e.OpeningBalance = Ledger.Round(r.OpeningBalance);
        e.OpeningDate = r.OpeningDate ?? Common.Clock.Today();
        e.Color = r.Color;
        e.Active = r.Active;
    }

    /// <summary>The current balance starts at the opening balance and moves with the entries; the opening balance only changes while the account has none</summary>
    public override async Task Validate(CrudContext context, FinancialAccount record, FinancialAccount? existing)
    {
        var db = context.Db;
        if (record.StoreId is { } store && !await db.Sql.Exists<Domain.Entities.Store>($"t.id = {store}"))
        {
            throw Problem.Invalid("storeId", "Loja não encontrada.").ToException();
        }
        if (existing is null)
        {
            record.CurrentBalance = record.OpeningBalance;
            return;
        }
        if (record.OpeningBalance != existing.OpeningBalance
            && await db.Sql.Exists<FinancialTransaction>($"t.account_id = {existing.Id}"))
        {
            throw Problem.Invalid("openingBalance", "A conta já tem lançamentos: o saldo inicial não pode mais mudar.").ToException();
        }
        record.CurrentBalance = Ledger.Round(existing.CurrentBalance + record.OpeningBalance - existing.OpeningBalance);
    }
}
