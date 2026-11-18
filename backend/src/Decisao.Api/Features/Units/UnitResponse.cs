namespace Decisao.Api.Features.Units;

public sealed record UnitResponse(Guid Id, string Code, string Description, short Decimals);
