using System.Text.Json.Nodes;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Validation;
using FastEndpoints;

namespace Decisao.Api.Features.Utils;

/// <summary>GET /v1/utils/cep/{cep}: public, as the signup uses it</summary>
public sealed class LookupCep(Lookups lookups) : EndpointWithoutRequest<JsonNode>
{
    public override void Configure()
    {
        Get("/v1/utils/cep/{cep}");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var raw = Route<string>("cep") ?? "";
        var cep = Cnpj.Normalize(raw);
        if (string.IsNullOrWhiteSpace(raw) || !Cnpj.IsValidZipCode(cep))
        {
            throw Problem.Invalid("cep", "CEP deve ter 8 dígitos.").ToException();
        }
        await Send.OkAsync(await lookups.Cep(cep, ct), ct);
    }
}

/// <summary>GET /v1/utils/cnpj/{cnpj}: public, as the signup uses it</summary>
public sealed class LookupCnpj(Lookups lookups) : EndpointWithoutRequest<JsonNode>
{
    public override void Configure()
    {
        Get("/v1/utils/cnpj/{cnpj}");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var cnpj = Cnpj.Normalize(Route<string>("cnpj") ?? "");
        if (!Cnpj.IsValid(cnpj))
        {
            throw Problem.Invalid("cnpj", "CNPJ inválido.").ToException();
        }
        await Send.OkAsync(await lookups.CnpjOf(cnpj, ct), ct);
    }
}

/// <summary>GET /v1/utils/ibge/cities?state=UF, for any signed-in user</summary>
public sealed class LookupCities(Lookups lookups) : EndpointWithoutRequest<JsonNode>
{
    public override void Configure()
    {
        Get("/v1/utils/ibge/cities");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await Resolve<Authenticator>().Caller();
        var state = (Query<string>("state", isRequired: false) ?? "").Trim().ToUpperInvariant();
        if (!Cnpj.IsValidState(state))
        {
            throw Problem.Invalid("state", "UF inválida.").ToException();
        }
        await Send.OkAsync(await lookups.Cities(state, ct), ct);
    }
}

/// <summary>GET /v1/utils/banks: the banks with a COMPE code, for any signed-in user</summary>
public sealed class LookupBanks(Lookups lookups) : EndpointWithoutRequest<JsonNode>
{
    public override void Configure()
    {
        Get("/v1/utils/banks");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await Resolve<Authenticator>().Caller();
        await Send.OkAsync(await lookups.Banks(ct), ct);
    }
}
