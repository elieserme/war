using Decisao.Api.Common.Json;

namespace Decisao.Api.Features.FinancialAccounts;

public sealed record FinancialAccountResponse(
    Guid Id, string Name, string Kind, Guid? StoreId, string? BankCode, string? BankName, string? Agency, string? AccountNumber,
    string? PixKey,
    [property: Scale(2)] decimal OpeningBalance,
    DateOnly OpeningDate,
    [property: Scale(2)] decimal CurrentBalance,
    string? Color, bool Active);
