using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Municipal;

namespace Decisao.Core.Api.Features.Fiscal;

public sealed class LocalNfseService(FiscalWorkerClient worker)
{
    internal void RequireConfigured() => worker.RequireConfigured();

    public async Task<FiscalCityCapabilityResponse> LookupCityAsync(string ibgeCode, CancellationToken ct)
    {
        if (ibgeCode.Length != 7 || !ibgeCode.All(char.IsAsciiDigit) || !int.TryParse(ibgeCode, out var ibge))
            throw ProblemException.BadRequest("Código IBGE inválido.");
        var city = await worker.CityAsync(ibge, ct);
        return new(ibgeCode, city.Name, city.State, city.Provider is not null, city.Provider, false);
    }

    public Task<MunicipalResult> ExecuteAsync(MunicipalRequest request, CancellationToken ct) =>
        worker.MunicipalAsync(request, ct);

    public Task<MunicipalResult> EmitMunicipalNfseAsync(
        int ibgeCode,
        bool production,
        byte[] pfxBytes,
        string pfxPassword,
        int rpsNumber,
        string rpsSeries,
        string providerCnpj,
        string providerIm,
        string customerDocument,
        string customerName,
        string serviceCode,
        string serviceDescription,
        decimal amount,
        decimal issRate,
        CancellationToken ct = default)
    {
        return worker.MunicipalAsync(new("issue", ibgeCode, production, pfxBytes, pfxPassword, rpsNumber,
            rpsSeries, providerCnpj, providerIm, customerDocument, customerName, serviceCode, serviceDescription,
            amount, issRate), ct);
    }
}
