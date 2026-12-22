namespace Decisao.Core.Municipal;

public sealed record CityQuery(int IbgeCode);
public sealed record MunicipalCity(string? Name, string? State, string? Provider, int Count);
public sealed record MunicipalRequest(string Action, int IbgeCode, bool Production, byte[] PfxBytes, string Password,
    int RpsNumber = 0, string RpsSeries = "", string ProviderCnpj = "", string ProviderIm = "",
    string CustomerDocument = "", string CustomerName = "", string ServiceCode = "", string ServiceDescription = "",
    decimal Amount = 0, decimal IssRate = 0, string Number = "", string Code = "", string Reason = "");

public sealed record MunicipalMessage(string Code, string Message);
public sealed record MunicipalResult(bool Authorized, string? Number, string? VerificationCode, string? Xml, MunicipalMessage[] Messages, bool Pending = false);
