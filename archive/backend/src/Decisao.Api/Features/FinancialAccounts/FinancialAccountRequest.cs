using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;

namespace Decisao.Api.Features.FinancialAccounts;

/// <summary>A cash, bank or wallet account; its current balance is kept by the entries</summary>
[BodyName("entity")]
public sealed class FinancialAccountRequest : IHasId
{
    public Guid? Id { get; init; }
    public string? Name { get; init; }

    /// <summary>cash, checking, savings, digital_wallet, card_receivables or investment</summary>
    public string? Kind { get; init; }

    /// <summary>Optional store of the account (the cash of a store)</summary>
    public Guid? StoreId { get; init; }

    /// <summary>COMPE code of the bank</summary>
    public string? BankCode { get; init; }

    public string? BankName { get; init; }
    public string? Agency { get; init; }
    public string? AccountNumber { get; init; }
    public string? PixKey { get; init; }
    public decimal OpeningBalance { get; init; }

    /// <summary>Today when not given</summary>
    public DateOnly? OpeningDate { get; init; }

    public string? Color { get; init; }
    public bool Active { get; init; } = true;
}
