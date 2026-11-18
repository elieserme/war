using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;

namespace Decisao.Api.Features.PaymentMethods;

/// <summary>How sales are paid (03 §8)</summary>
[BodyName("entity")]
public sealed class PaymentMethodRequest : IHasId
{
    public Guid? Id { get; init; }
    public string? Name { get; init; }

    /// <summary>cash, pix, debit_card, credit_card, bank_slip, bank_transfer, store_credit, voucher or other</summary>
    public string? Kind { get; init; }

    /// <summary>Account where the money goes</summary>
    public Guid? FinancialAccountId { get; init; }

    /// <summary>Fee of the card operator</summary>
    public decimal FeePercent { get; init; }

    /// <summary>D+N</summary>
    public int DaysToSettle { get; init; }

    public short MaxInstallments { get; init; } = 1;

    /// <summary>Store credit and bank slip: the sale leaves an open receivable</summary>
    public bool GeneratesReceivable { get; init; }

    /// <summary>Cash: the payment may be larger, with change</summary>
    public bool AllowsChange { get; init; }

    public bool AvailableInPos { get; init; } = true;
    public int SortOrder { get; init; }
    public bool Active { get; init; } = true;
}
