using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Decisao.Api.Core;
using Microsoft.Extensions.Caching.Memory;

namespace Decisao.Api.Util;

/// <summary>
/// Lookups of public data in external services (04 §13), cached per instance: CEP 30 days,
/// CNPJ 7 days, cities and banks 30 days. Failures are not cached. With
/// EXTERNAL_LOOKUPS_ENABLED=false nothing is called and every lookup answers 503.
/// </summary>
public sealed class Lookups(HttpClient http, Settings settings, IMemoryCache cache, ILogger<Lookups> log)
{
    public sealed record Address(string? ZipCode, string? Street, string? District, string? City, string? CityIbgeCode, string? State);

    public sealed record CompanyAddress(string? ZipCode, string? Street, string? Number, string? Complement, string? District,
        string? City, string? CityIbgeCode, string? State);

    public sealed record Cnae(string Code, string? Description);

    public sealed record CompanyData(string? Cnpj, string? LegalName, string? TradeName, string? Status, DateOnly? OpenedAt,
        Cnae? Cnae, string? Email, string? Phone, CompanyAddress Address);

    public sealed record City(string IbgeCode, string? Name);

    public sealed record Bank(string Code, string? Name, string? FullName, string? Ispb);

    private sealed record BrasilCep(string? Cep, string? State, string? City, string? Neighborhood, string? Street, BrasilIbge? Ibge);

    private sealed record BrasilIbge(string? City);

    private sealed record BrasilCnpj(
        string? Cnpj,
        [property: JsonPropertyName("razao_social")] string? LegalName,
        [property: JsonPropertyName("nome_fantasia")] string? TradeName,
        [property: JsonPropertyName("descricao_situacao_cadastral")] string? Status,
        [property: JsonPropertyName("data_inicio_atividade")] string? OpenedAt,
        [property: JsonPropertyName("cnae_fiscal")] long? CnaeCode,
        [property: JsonPropertyName("cnae_fiscal_descricao")] string? CnaeDescription,
        string? Email,
        [property: JsonPropertyName("ddd_telefone_1")] string? Phone,
        string? Cep,
        [property: JsonPropertyName("descricao_tipo_de_logradouro")] string? StreetType,
        string? Logradouro,
        string? Numero,
        string? Complemento,
        string? Bairro,
        string? Municipio,
        [property: JsonPropertyName("codigo_municipio_ibge")] long? CityIbgeCode,
        string? Uf);

    private sealed record BrasilBank(string? Ispb, string? Name, int? Code, string? FullName);

    private sealed record ViaCep(string? Cep, string? Logradouro, string? Bairro, string? Localidade, string? Uf, string? Ibge,
        JsonElement? Erro);

    private sealed record IbgeCity(long Id, string? Nome);

    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    private sealed class NotFound : Exception;

    // BrasilAPI first; ViaCEP when BrasilAPI fails for another reason than an unknown CEP
    public Task<Address> Cep(string cep) => Cached("cep:" + cep, TimeSpan.FromDays(30), async () =>
    {
        RequireEnabled();
        try
        {
            var found = await Get<BrasilCep>($"{settings.BrasilApiUrl}/cep/v2/{cep}");
            return new Address(Digits(found.Cep), Blank(found.Street), Blank(found.Neighborhood), Blank(found.City),
                found.Ibge is null ? null : Blank(found.Ibge.City), found.State);
        }
        catch (NotFound)
        {
            throw NotFoundProblem("CEP não encontrado.");
        }
        catch (Exception e)
        {
            log.LogWarning("BrasilAPI failed for CEP {Cep} ({Message}), trying ViaCEP", cep, e.Message);
        }
        var via = await Call(() => Get<ViaCep>($"{settings.ViaCepUrl}/ws/{cep}/json/"), "CEP não encontrado.");
        if (via.Erro is { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined })
        {
            throw NotFoundProblem("CEP não encontrado.");
        }
        return new Address(Digits(via.Cep), Blank(via.Logradouro), Blank(via.Bairro), Blank(via.Localidade), Blank(via.Ibge), via.Uf);
    });

    public Task<CompanyData> Cnpj(string cnpj) => Cached("cnpj:" + cnpj, TimeSpan.FromDays(7), async () =>
    {
        RequireEnabled();
        var found = await Call(() => Get<BrasilCnpj>($"{settings.BrasilApiUrl}/cnpj/v1/{cnpj}"), "CNPJ não encontrado.");
        var street = found.StreetType is null || found.Logradouro is null
            || found.Logradouro.ToUpperInvariant().StartsWith(found.StreetType.ToUpperInvariant())
                ? found.Logradouro
                : found.StreetType + " " + found.Logradouro;
        return new CompanyData(found.Cnpj, Blank(found.LegalName), Blank(found.TradeName), Blank(found.Status),
            found.OpenedAt is null ? null : DateOnly.Parse(found.OpenedAt, CultureInfo.InvariantCulture),
            found.CnaeCode is null ? null : new Cnae(found.CnaeCode.Value.ToString("D7", CultureInfo.InvariantCulture), Blank(found.CnaeDescription)),
            Blank(found.Email), Digits(found.Phone),
            new CompanyAddress(Digits(found.Cep), Blank(street), Blank(found.Numero), Blank(found.Complemento), Blank(found.Bairro),
                Blank(found.Municipio), found.CityIbgeCode?.ToString(CultureInfo.InvariantCulture), found.Uf));
    });

    public Task<List<City>> Cities(string state) => Cached("cities:" + state, TimeSpan.FromDays(30), async () =>
    {
        RequireEnabled();
        var cities = await Call(() => Get<List<IbgeCity>>($"{settings.IbgeUrl}/api/v1/localidades/estados/{state}/municipios"),
            "UF não encontrada.");
        return cities.Select(c => new City(c.Id.ToString(CultureInfo.InvariantCulture), c.Nome))
            .OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
    });

    // Only banks with a COMPE code, by code
    public Task<List<Bank>> Banks() => Cached("banks", TimeSpan.FromDays(30), async () =>
    {
        RequireEnabled();
        var banks = await Call(() => Get<List<BrasilBank>>($"{settings.BrasilApiUrl}/banks/v1"), "Lista de bancos indisponível.");
        return banks.Where(b => b.Code is not null)
            .Select(b => new Bank(b.Code!.Value.ToString("D3", CultureInfo.InvariantCulture), b.Name, b.FullName, b.Ispb))
            .OrderBy(b => b.Code, StringComparer.Ordinal).ToList();
    });

    private async Task<T> Cached<T>(string key, TimeSpan ttl, Func<Task<T>> load)
    {
        if (cache.TryGetValue(key, out T? found) && found is not null)
        {
            return found;
        }
        var value = await load();
        cache.Set(key, value, ttl);
        return value;
    }

    private async Task<T> Get<T>(string url)
    {
        using var response = await http.GetAsync(url);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new NotFound();
        }
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(Wire) ?? throw new InvalidOperationException("Empty answer of " + url);
    }

    private void RequireEnabled()
    {
        if (!settings.ExternalLookupsEnabled)
        {
            throw new Problem(503, "lookups_disabled", "Consulta indisponível",
                "As consultas externas estão desligadas (EXTERNAL_LOOKUPS_ENABLED=false).");
        }
    }

    private async Task<T> Call<T>(Func<Task<T>> request, string notFound)
    {
        try
        {
            return await request();
        }
        catch (NotFound)
        {
            throw NotFoundProblem(notFound);
        }
        catch (Exception e) when (e is not Problem)
        {
            log.LogWarning("External lookup failed: {Message}", e.Message);
            throw new Problem(503, "lookup_unavailable", "Consulta indisponível",
                "O serviço de consulta não respondeu. Tente de novo ou preencha os dados manualmente.");
        }
    }

    private static Problem NotFoundProblem(string detail) => new(404, "not_found", "Não encontrado", detail);

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Digits(string? value)
    {
        var digits = Documents.OnlyDigits(value);
        return string.IsNullOrEmpty(digits) ? null : digits;
    }
}

/// <summary>
/// Lookups of public data (04 §13). CEP and CNPJ are public, as the signup uses them;
/// cities and banks need a session. And the enums of the API with their labels.
/// </summary>
public sealed class UtilEndpoints : ApiEndpoint
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/v1/utils").WithTags("Utils");
        group.On<UtilEndpoints>("GET", "/cep/{cep}", e => e.Cep(), anonymous: true).Produces<Lookups.Address>()
            .ProducesNotFound();
        group.On<UtilEndpoints>("GET", "/cnpj/{cnpj}", e => e.Cnpj(), anonymous: true).Produces<Lookups.CompanyData>()
            .ProducesNotFound();
        group.On<UtilEndpoints>("GET", "/ibge/cities", e => e.Cities()).WithQuery("state").Produces<List<Lookups.City>>();
        group.On<UtilEndpoints>("GET", "/banks", e => e.Banks()).Produces<List<Lookups.Bank>>();
        app.MapGroup("/v1/enums").WithTags("Enums").On<UtilEndpoints>("GET", "/", _ => Task.FromResult(Core.Http.Json(Enums.All)))
            .Produces<Dictionary<string, List<Enums.Option>>>();
    }

    private async Task<IResult> Cep()
    {
        var digits = Documents.Digits(Http.Request.RouteValues["cep"] as string);
        if (!Documents.IsValidZipCode(digits))
        {
            throw Problem.Validation("cep", "CEP deve ter 8 dígitos.");
        }
        return Core.Http.Json(await Service<Lookups>().Cep(digits!));
    }

    private async Task<IResult> Cnpj()
    {
        var value = Documents.NormalizeCnpj(Http.Request.RouteValues["cnpj"] as string);
        if (!Documents.IsValidCnpj(value))
        {
            throw Problem.Validation("cnpj", "CNPJ inválido.");
        }
        return Core.Http.Json(await Service<Lookups>().Cnpj(value!));
    }

    private async Task<IResult> Cities()
    {
        var uf = Query("state")?.Trim().ToUpperInvariant();
        if (!Documents.IsValidState(uf))
        {
            throw Problem.Validation("state", "UF inválida.");
        }
        return Core.Http.Json(await Service<Lookups>().Cities(uf!));
    }

    private async Task<IResult> Banks() => Core.Http.Json(await Service<Lookups>().Banks());
}
