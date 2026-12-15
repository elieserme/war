using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Settings;
using Decisao.Api.Common.Validation;

namespace Decisao.Api.Features.Utils;

/// <summary>
/// Lookups of public data in external services (04 §13), cached per instance: CEP 30 days,
/// CNPJ 7 days, cities and banks 30 days. Failures are not cached. With
/// EXTERNAL_LOOKUPS_ENABLED=false nothing is called and every lookup answers 503.
/// </summary>
public sealed class Lookups(AppSettings settings, ILogger<Lookups> log)
{
    /// <summary>One client for the instance: the cache lives as long, and DNS changes are seen every 5 minutes</summary>
    private readonly HttpClient http = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = TimeSpan.FromSeconds(5),
    };

    private readonly Cache ceps = new(TimeSpan.FromDays(30));
    private readonly Cache cnpjs = new(TimeSpan.FromDays(7));
    private readonly Cache lists = new(TimeSpan.FromDays(30));

    private string BrasilApi => settings.BrasilApiUrl.TrimEnd('/');
    private string ViaCep => settings.ViaCepUrl.TrimEnd('/');
    private string Ibge => settings.IbgeUrl.TrimEnd('/');

    private sealed class Cache(TimeSpan ttl)
    {
        private readonly ConcurrentDictionary<string, (JsonNode Value, DateTime Expires)> entries = new();

        public JsonNode? Get(string key) =>
            entries.TryGetValue(key, out var e) && DateTime.UtcNow < e.Expires ? e.Value.DeepClone() : null;

        public void Put(string key, JsonNode value)
        {
            if (entries.Count >= 50_000)
            {
                entries.Clear();
            }
            entries[key] = (value.DeepClone(), DateTime.UtcNow + ttl);
        }
    }

    /// <summary>A 404 of the service</summary>
    private sealed class NotFound : Exception;

    private void RequireEnabled()
    {
        if (!settings.ExternalLookupsEnabled)
        {
            throw new Problem(503, "lookups_disabled", "Consulta indisponível",
                "As consultas externas estão desligadas (EXTERNAL_LOOKUPS_ENABLED=false).").ToException();
        }
    }

    /// <summary>The most read of an answer of the CEP and CNPJ services</summary>
    private const int MaxLookupBytes = 1 << 20;

    private async Task<JsonNode?> Get(string url, CancellationToken ct)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            throw new NotFound();
        }
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"{url} answered {(int)response.StatusCode}");
        }
        // At most MaxLookupBytes of the answer are read (API-26)
        await using var body = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[MaxLookupBytes + 1];
        var read = await body.ReadAtLeastAsync(buffer, buffer.Length, false, ct);
        if (read > MaxLookupBytes)
        {
            throw new HttpRequestException($"{url} answered more than {MaxLookupBytes} bytes");
        }
        return JsonNode.Parse(buffer.AsSpan(0, read));
    }

    /// <summary>A 404 of the service is 404 with the detail; any other failure is 503</summary>
    private async Task<JsonNode?> Fetch(string url, string notFound, CancellationToken ct)
    {
        try
        {
            return await Get(url, ct);
        }
        catch (NotFound)
        {
            throw Problem.NotFoundBecause(notFound).ToException();
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning("External lookup failed: {Error}", e.Message);
            throw new Problem(503, "lookup_unavailable", "Consulta indisponível",
                "O serviço de consulta não respondeu. Tente de novo ou preencha os dados manualmente.").ToException();
        }
    }

    /// <summary>A JSON string or number as text</summary>
    private static string? Text(JsonNode? node) => node is JsonValue v
        ? v.GetValueKind() switch
        {
            JsonValueKind.String => v.GetValue<string>(),
            JsonValueKind.Number => v.ToJsonString(),
            _ => null,
        }
        : null;

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string? Digits(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : Cnpj.OnlyDigits(text) is { Length: > 0 } d ? d : null;

    private static string? StringOnly(JsonNode? node) => node is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    /// <summary>BrasilAPI first; ViaCEP when BrasilAPI fails for another reason than an unknown CEP</summary>
    public async Task<JsonNode> Cep(string cep, CancellationToken ct)
    {
        if (ceps.Get(cep) is { } cached)
        {
            return cached;
        }
        RequireEnabled();
        JsonObject address;
        try
        {
            var brasil = await Get($"{BrasilApi}/cep/v2/{cep}", ct);
            string? S(string key) => Text(brasil?[key]);
            address = new JsonObject
            {
                ["zipCode"] = Digits(S("cep")), ["street"] = Blank(S("street")), ["district"] = Blank(S("neighborhood")),
                ["city"] = Blank(S("city")), ["cityIbgeCode"] = brasil?["ibge"] is JsonObject i ? Blank(Text(i["city"])) : null,
                ["state"] = S("state"),
            };
        }
        catch (NotFound)
        {
            throw Problem.NotFoundBecause("CEP não encontrado.").ToException();
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning("BrasilAPI failed for the CEP {Cep}, trying ViaCEP: {Error}", cep, e.Message);
            var via = await Fetch($"{ViaCep}/ws/{cep}/json/", "CEP não encontrado.", ct);
            if (via?["erro"] is not null)
            {
                throw Problem.NotFoundBecause("CEP não encontrado.").ToException();
            }
            string? S(string key) => StringOnly(via?[key]);
            address = new JsonObject
            {
                ["zipCode"] = Digits(S("cep")), ["street"] = Blank(S("logradouro")), ["district"] = Blank(S("bairro")),
                ["city"] = Blank(S("localidade")), ["cityIbgeCode"] = Blank(S("ibge")), ["state"] = S("uf"),
            };
        }
        ceps.Put(cep, address);
        return address;
    }

    public async Task<JsonNode> CnpjOf(string cnpj, CancellationToken ct)
    {
        if (cnpjs.Get(cnpj) is { } cached)
        {
            return cached;
        }
        RequireEnabled();
        var found = await Fetch($"{BrasilApi}/cnpj/v1/{cnpj}", "CNPJ não encontrado.", ct);
        string? S(string key) => Text(found?[key]);
        var street = S("logradouro");
        if (S("descricao_tipo_de_logradouro") is { } kind && street is not null
            && !street.ToUpperInvariant().StartsWith(kind.ToUpperInvariant(), StringComparison.Ordinal))
        {
            street = kind + " " + street;
        }
        JsonObject? cnae = null;
        if (found?["cnae_fiscal"] is JsonValue c && c.GetValueKind() == JsonValueKind.Number && c.TryGetValue<long>(out var code))
        {
            cnae = new JsonObject { ["code"] = code.ToString("D7", CultureInfo.InvariantCulture), ["description"] = Blank(S("cnae_fiscal_descricao")) };
        }
        var data = new JsonObject
        {
            ["cnpj"] = S("cnpj"), ["legalName"] = Blank(S("razao_social")), ["tradeName"] = Blank(S("nome_fantasia")),
            ["status"] = Blank(S("descricao_situacao_cadastral")), ["openedAt"] = S("data_inicio_atividade"), ["cnae"] = cnae,
            ["email"] = Blank(S("email")), ["phone"] = Digits(S("ddd_telefone_1")),
            ["address"] = new JsonObject
            {
                ["zipCode"] = Digits(S("cep")), ["street"] = Blank(street), ["number"] = Blank(S("numero")),
                ["complement"] = Blank(S("complemento")), ["district"] = Blank(S("bairro")), ["city"] = Blank(S("municipio")),
                ["cityIbgeCode"] = S("codigo_municipio_ibge"), ["state"] = S("uf"),
            },
        };
        cnpjs.Put(cnpj, data);
        return data;
    }

    public async Task<JsonNode> Cities(string state, CancellationToken ct)
    {
        var key = "cities:" + state;
        if (lists.Get(key) is { } cached)
        {
            return cached;
        }
        RequireEnabled();
        var found = await Fetch($"{Ibge}/api/v1/localidades/estados/{state}/municipios", "UF não encontrada.", ct);
        var cities = (found as JsonArray ?? [])
            .Select(c => (Code: Text(c?["id"]), Name: Text(c?["nome"])))
            // None before any name
            .OrderBy(c => c.Name is not null).ThenBy(c => c.Name, StringComparer.Ordinal)
            .Select(c => (JsonNode)new JsonObject { ["ibgeCode"] = c.Code, ["name"] = c.Name });
        var list = new JsonArray(cities.ToArray());
        lists.Put(key, list);
        return list;
    }

    /// <summary>Only the banks with a COMPE code, by code</summary>
    public async Task<JsonNode> Banks(CancellationToken ct)
    {
        if (lists.Get("banks") is { } cached)
        {
            return cached;
        }
        RequireEnabled();
        var found = await Fetch($"{BrasilApi}/banks/v1", "Lista de bancos indisponível.", ct);
        var banks = (found as JsonArray ?? [])
            .Where(b => b?["code"] is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<long>(out _))
            .Select(b => (Code: b!["code"]!.GetValue<long>().ToString("D3", CultureInfo.InvariantCulture), Bank: b))
            .OrderBy(b => b.Code, StringComparer.Ordinal)
            .Select(b => (JsonNode)new JsonObject
            {
                ["code"] = b.Code, ["name"] = Text(b.Bank["name"]), ["fullName"] = Text(b.Bank["fullName"]), ["ispb"] = Text(b.Bank["ispb"]),
            });
        var list = new JsonArray(banks.ToArray());
        lists.Put("banks", list);
        return list;
    }
}
