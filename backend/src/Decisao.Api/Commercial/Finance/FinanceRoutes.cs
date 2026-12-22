using Decisao.Api.Auth;
using Decisao.Domain.Commercial;

namespace Decisao.Api.Commercial;

internal sealed record Due(DateOnly DueDate, decimal Amount, Guid? Id = null, Guid? PaymentMethodId = null);
internal sealed record TitleInput(string Kind, string Description, decimal TotalAmount, Guid? Id = null,
    Guid? StoreId = null, Guid? PartnerId = null, Guid? CategoryId = null, Guid? CostCenterId = null,
    DateOnly? IssueDate = null, DateOnly? CompetenceDate = null, string? DocumentNumber = null, string? Notes = null,
    Guid? PaymentTermId = null, DateOnly? FirstDueDate = null, Due[]? Installments = null, object? Repeat = null);
internal sealed record Payment(Guid InstallmentId, decimal? Amount = null, decimal Interest = 0, decimal Fine = 0,
    decimal Discount = 0, decimal Fee = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    decimal? ExpectedRemaining = null);
internal sealed record CashInput(Guid AccountId = default, Guid? Id = null, decimal? Amount = null,
    decimal Interest = 0, decimal Fine = 0, decimal Discount = 0, decimal Fee = 0, Payment[]? Items = null,
    DateOnly? TransactionDate = null, string? Description = null, string? Direction = null,
    Guid? CategoryId = null, Guid? CostCenterId = null, Guid FromAccountId = default,
    Guid ToAccountId = default, DateOnly? TransferDate = null, DateOnly? PaymentDate = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    decimal? ExpectedRemaining = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    Guid? PaymentMethodId = null);
internal sealed record FinanceAction(string? Reason = null, Guid? Id = null);
internal sealed record ImportInput(Guid AccountId, string Ofx);
internal sealed record MatchInput(Guid? TransactionId);

internal static class FinanceRoutes
{
    /// <summary>Maps accounts, settlements, statements and reconciliation operations.</summary>
    internal static void MapFinance(this RouteGroupBuilder api)
    {
        api.MapPost("/ledger/late-sales/approve", (AuthFlow f, LateSaleInput input) => f.Commercial.Finance.ApproveLateSale(input));
        api.MapGet("/ledger/late-sales/{saleId:guid}", (AuthFlow f, Guid saleId) => f.Commercial.Finance.LateSaleHistory(saleId));
        api.MapGet("/ledger/periods/{month}", (AuthFlow f, string month) => f.Commercial.Finance.PeriodHistory(month));
        api.MapPost("/ledger/periods/{month}/close", (AuthFlow f, string month, PeriodInput input) =>
            f.Commercial.Finance.ChangePeriod(month, input, true));
        api.MapPost("/ledger/periods/{month}/reopen", (AuthFlow f, string month, PeriodInput input) =>
            f.Commercial.Finance.ChangePeriod(month, input, false));
        // Registers common finance catalog endpoints for one row type.
        void Register<T>(string name) where T : FinanceRow
        {
            var group = api.MapGroup("/" + name);
            var permission = name.Replace('-', '_');
            group.MapPost("", (AuthFlow f, T body) => f.Commercial.Finance.SaveFinance(body, permission));
            group.MapPut("/{id:guid}", (AuthFlow f, Guid id, T body) => f.Commercial.Finance.SaveFinance(body, permission, id));
            group.MapGet("", (AuthFlow f) => f.Commercial.Finance.FinanceList<T>(permission));
            group.MapGet("/{id:guid}", (AuthFlow f, Guid id) => f.Commercial.Finance.FinanceList<T>(permission, id));
        }
        Register<FinanceAccount>("financial-accounts");
        Register<FinanceCategory>("financial-categories");
        Register<CostCenter>("cost-centers");
        api.MapGet("/financial-accounts/{id:guid}/statement", (AuthFlow f, Guid id) => f.Commercial.Finance.Statement(id));
        api.MapGet("/financial-titles", (AuthFlow f) => f.Commercial.Finance.Titles());
        api.MapGet("/financial-titles/{id:guid}", (AuthFlow f, Guid id) => f.Commercial.Finance.Titles(id));
        api.MapPost("/financial-titles", (AuthFlow f, TitleInput body) => f.Commercial.Finance.NewTitle(body));
        api.MapPost("/financial-titles/{id:guid}/cancel", (AuthFlow f, Guid id, FinanceAction body) => f.Commercial.Finance.CancelTitle(id, body));
        api.MapGet("/financial-installments", (AuthFlow f) => f.Commercial.Finance.Installments());
        api.MapPost("/financial-installments/{id:guid}/settle", (AuthFlow f, Guid id, CashInput body) => f.Commercial.Finance.PostCash("settlement", body, id));
        api.MapPost("/financial-installments/settle-batch", (AuthFlow f, CashInput body) => f.Commercial.Finance.PostCash("settlement", body));
        api.MapPost("/financial-transactions", (AuthFlow f, CashInput body) => f.Commercial.Finance.PostCash("manual", body));
        api.MapGet("/financial-transactions", (AuthFlow f) => f.Commercial.Finance.Transactions());
        api.MapPost("/financial-transactions/{id:guid}/reverse", (AuthFlow f, Guid id, FinanceAction? body) => f.Commercial.Finance.ReverseCash(id, body));
        api.MapPost("/financial-transfers", (AuthFlow f, CashInput body) => f.Commercial.Finance.PostCash("transfer", body));
        api.MapGet("/financial-transfers", (AuthFlow f) => f.Commercial.Finance.Transfers());
        api.MapDelete("/financial-transfers/{id:guid}", (AuthFlow f, Guid id) => f.Commercial.Finance.ReverseCash(id, null, true));
        api.MapPost("/bank-statements/import-ofx", (AuthFlow f, ImportInput body) => f.Commercial.Finance.ImportOfx(body));
        api.MapGet("/bank-statements", (AuthFlow f) => f.Commercial.Finance.BankLines());
        api.MapPost("/bank-statements/{id:guid}/reconcile", (AuthFlow f, Guid id, MatchInput body) => f.Commercial.Finance.MatchBank(id, body));
        api.MapGet("/reports/cash-flow", (AuthFlow f) => f.Commercial.Finance.CashFlow());
        api.MapGet("/reports/dre", (AuthFlow f) => f.Commercial.Finance.Dre());
    }
}
