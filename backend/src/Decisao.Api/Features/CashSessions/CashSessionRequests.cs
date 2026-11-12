using Decisao.Api.Common.Http;
using Decisao.Api.Common.Validation;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.CashSessions;

/// <summary>POST /v1/cash-sessions/open</summary>
[BodyName("open")]
public sealed class OpenRequest
{
    public Guid? StoreId { get; init; }

    /// <summary>The cash account the money is in</summary>
    public Guid? FinancialAccountId { get; init; }

    public decimal? OpeningAmount { get; init; }

    /// <summary>The opening amount comes from this account (a transfer into the cash)</summary>
    public Guid? FromAccountId { get; init; }
}

/// <summary>POST /v1/cash-sessions/{id}/withdrawal and /supply</summary>
[BodyName("move")]
public sealed class MoveRequest
{
    public decimal? Amount { get; init; }
    public string? Description { get; init; }
}

/// <summary>POST /v1/cash-sessions/{id}/close</summary>
[BodyName("close")]
public sealed class CloseRequest
{
    public decimal? ClosingAmountDeclared { get; init; }
    public string? Notes { get; init; }
}

public sealed class OpenValidator : Validator<OpenRequest>
{
    public OpenValidator()
    {
        RuleFor(r => r.StoreId).Required();
        RuleFor(r => r.FinancialAccountId).Required();
        RuleFor(r => r.OpeningAmount).DecimalMin("0", true).Digits(13, 2);
    }
}

public sealed class MoveValidator : Validator<MoveRequest>
{
    public MoveValidator()
    {
        RuleFor(r => r.Amount).Required().DecimalMin("0", false).Digits(13, 2);
        RuleFor(r => r.Description).MaxLength(255);
    }
}

public sealed class CloseValidator : Validator<CloseRequest>
{
    public CloseValidator()
    {
        RuleFor(r => r.ClosingAmountDeclared).Required().DecimalMin("0", true).Digits(13, 2);
        RuleFor(r => r.Notes).MaxLength(5000);
    }
}
