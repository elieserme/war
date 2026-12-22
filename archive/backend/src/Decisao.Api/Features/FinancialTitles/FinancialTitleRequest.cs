using System.Text.Json.Serialization;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;

namespace Decisao.Api.Features.FinancialTitles;

/// <summary>
/// An account receivable or payable. Instead of the installments the body may give
/// paymentTermId (and firstDueDate) to split the total by the term; without either, one
/// installment due on the issue date.
/// </summary>
[BodyName("entity")]
public sealed class FinancialTitleRequest : IHasId
{
    public Guid? Id { get; init; }

    /// <summary>receivable or payable</summary>
    public string? Kind { get; init; }

    public Guid? PartnerId { get; init; }
    public string? Description { get; init; }
    public Guid? CategoryId { get; init; }
    public Guid? CostCenterId { get; init; }
    public Guid? StoreId { get; init; }

    /// <summary>Today when not given</summary>
    public DateOnly? IssueDate { get; init; }

    /// <summary>Accrual date (DRE); the issue date when not given</summary>
    public DateOnly? CompetenceDate { get; init; }

    public decimal? TotalAmount { get; init; }
    public string? DocumentNumber { get; init; }
    public string? Notes { get; init; }
    public List<FinancialInstallmentRequest>? Installments { get; init; }

    /// <summary>Splits the total by the term (not kept)</summary>
    public Guid? PaymentTermId { get; init; }

    /// <summary>The start of the term; the issue date when not given (not kept)</summary>
    public DateOnly? FirstDueDate { get; init; }

    /// <summary>
    /// On the creation: repeats the title (this one and count-1 copies), each one a frequency
    /// (weekly, monthly or yearly) after the other: {frequency, count} (not kept)
    /// </summary>
    public System.Text.Json.Nodes.JsonNode? Repeat { get; init; }

    /// <summary>The number and code of a restored title</summary>
    [JsonIgnore]
    public long? RestoredNumber { get; set; }

    [JsonIgnore]
    public string? RestoredCode { get; set; }
}

public sealed class FinancialInstallmentRequest : IChildRequest
{
    public Guid? Id { get; init; }
    public DateOnly? DueDate { get; init; }
    public decimal? Amount { get; init; }
    public Guid? PaymentMethodId { get; init; }
    public string? BarCode { get; init; }
    public string? PixCopyPaste { get; init; }
}
