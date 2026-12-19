using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Util;

public sealed record EnumOption(
    [property: JsonPropertyName("value")] string Value,
    [property: JsonPropertyName("label")] string Label);

public sealed record CepLookupResponse(
    [property: JsonPropertyName("zipCode")] string ZipCode,
    [property: JsonPropertyName("street")] string? Street,
    [property: JsonPropertyName("district")] string? District,
    [property: JsonPropertyName("city")] string? City,
    [property: JsonPropertyName("state")] string? State,
    [property: JsonPropertyName("cityIbgeCode")] string? CityIbgeCode);

public sealed record IbgeCityResponse(
    [property: JsonPropertyName("ibgeCode")] string IbgeCode,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("state")] string State);

public sealed record BankLookupResponse(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("fullName")] string FullName,
    [property: JsonPropertyName("ispb")] string Ispb);

public sealed record ServiceCodeItem(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("item")] string Item);

/// <summary>
/// Port of api/internal/util: resilient public/authenticated lookups (ViaCEP, BrasilAPI, IBGE) and pt-BR enum catalog.
/// </summary>
public static class UtilEndpoints
{
    private static readonly HashSet<string> ValidStates = new(StringComparer.Ordinal)
    {
        "AC","AL","AP","AM","BA","CE","DF","ES","GO","MA","MT","MS","MG","PA","PB","PR","PE","PI","RJ","RN","RS","RO","RR","SC","SP","SE","TO"
    };

    private static readonly ConcurrentDictionary<string, IbgeCityResponse[]> CitiesCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, BankLookupResponse[]> BanksCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, JsonObject> CnpjCache = new(StringComparer.Ordinal);
    private static readonly Lazy<ServiceCodeItem[]> ServiceCodesCache = new(LoadServiceCodes);

    private static ServiceCodeItem[] LoadServiceCodes()
    {
        var asm = typeof(UtilEndpoints).Assembly;
        using var stream = asm.GetManifestResourceStream("Decisao.Core.Api.Features.Util.servicecodes.json");
        if (stream is null) return [];
        return JsonSerializer.Deserialize(stream, Infrastructure.Serialization.AppJsonContext.Default.ServiceCodeItemArray) ?? [];
    }

    public static readonly Dictionary<string, EnumOption[]> EnumCatalog = new(StringComparer.Ordinal)
    {
        ["taxRegime"] =
        [
            new("mei", "MEI"),
            new("simples_nacional", "Simples Nacional"),
            new("simples_excesso", "Simples Nacional (excesso)"),
            new("lucro_presumido", "Lucro Presumido"),
            new("lucro_real", "Lucro Real")
        ],
        ["personType"] =
        [
            new("individual", "Pessoa Física"),
            new("company", "Pessoa Jurídica")
        ],
        ["paymentMethodKind"] =
        [
            new("cash", "Dinheiro"),
            new("pix", "PIX"),
            new("debit_card", "Cartão de débito"),
            new("credit_card", "Cartão de crédito"),
            new("bank_slip", "Boleto"),
            new("bank_transfer", "Transferência"),
            new("store_credit", "Crediário"),
            new("voucher", "Vale / Voucher"),
            new("other", "Outro")
        ],
        ["salesOrderStatus"] =
        [
            new("draft", "Rascunho"),
            new("quote", "Orçamento"),
            new("confirmed", "Confirmado"),
            new("completed", "Concluído"),
            new("cancelled", "Cancelado"),
            new("expired", "Expirado")
        ],
        ["serviceOrderStatus"] =
        [
            new("open", "Aberta"),
            new("diagnosing", "Em diagnóstico"),
            new("awaiting_approval", "Aguardando aprovação"),
            new("approved", "Aprovada"),
            new("in_progress", "Em execução"),
            new("awaiting_parts", "Aguardando peças"),
            new("completed", "Concluída"),
            new("delivered", "Entregue"),
            new("cancelled", "Cancelada")
        ],
        ["financialTitleKind"] =
        [
            new("receivable", "A receber"),
            new("payable", "A pagar")
        ],
        ["financialTitleStatus"] =
        [
            new("open", "Em aberto"),
            new("partial", "Parcial"),
            new("paid", "Pago"),
            new("cancelled", "Cancelado")
        ]
    };

    public static void MapUtilEndpoints(this IEndpointRouteBuilder routes)
    {
        var utils = routes.MapGroup("/v1/utils").WithTags("Utils");

        utils.MapGet("/cep/{cep}", LookupCepAsync).WithSummary("Lookup Brazilian postal code (CEP) via ViaCEP");
        utils.MapGet("/cnpj/{cnpj}", LookupCnpjAsync).WithSummary("Lookup Brazilian company (CNPJ) via BrasilAPI");
        utils.MapGet("/ibge/cities", LookupIbgeCitiesAsync).WithSummary("List IBGE municipalities for a Brazilian state (UF)");
        utils.MapGet("/banks", LookupBanksAsync).WithSummary("List Brazilian banks (COMPE code and name)");
        utils.MapGet("/service-codes", ListServiceCodesAsync).WithSummary("List LC 116/2003 municipal service codes");
        utils.MapGet("/service-codes/{code}", GetServiceCodeAsync).WithSummary("Get an LC 116/2003 service code by code");

        routes.MapGet("/v1/enums", async (HttpContext ctx, CancellationToken ct) =>
        {
            await AuthHelpers.AuthenticateAsync(ctx, ct);
            return Results.Ok(EnumCatalog);
        }).WithTags("Utils").WithSummary("Get pt-BR enum catalog");
    }

    private static async Task<IResult> ListServiceCodesAsync(HttpContext ctx, CancellationToken ct)
    {
        await AuthHelpers.AuthenticateAsync(ctx, ct);
        var q = ctx.Request.Query["q"].FirstOrDefault()?.Trim();
        var all = ServiceCodesCache.Value;
        if (string.IsNullOrEmpty(q))
            return Results.Ok(all);

        var filtered = all.Where(s =>
            s.Code.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            s.Description.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            s.Item.Contains(q, StringComparison.OrdinalIgnoreCase)).ToArray();
        return Results.Ok(filtered);
    }

    private static async Task<IResult> GetServiceCodeAsync(HttpContext ctx, string code, CancellationToken ct)
    {
        await AuthHelpers.AuthenticateAsync(ctx, ct);
        var normalized = code.Trim().Replace(".", string.Empty, StringComparison.Ordinal);
        var found = ServiceCodesCache.Value.FirstOrDefault(s =>
            string.Equals(s.Code, code.Trim(), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(s.Code, normalized, StringComparison.OrdinalIgnoreCase));
        if (found is null)
            throw ProblemException.NotFound("Código de serviço");
        return Results.Ok(found);
    }

    private static void RequireLookupsEnabled(AppSettings settings)
    {
        if (!settings.ExternalLookupsEnabled)
            throw ProblemException.Unavailable("lookups_disabled", "Consulta externa desabilitada", "As consultas externas estão desabilitadas.");
    }

    private static async Task<IResult> LookupCepAsync(string cep, AppSettings settings, IHttpClientFactory httpFactory, CancellationToken ct)
    {
        var digits = DocumentValidator.DigitsOnly(cep);
        if (digits.Length != 8)
            throw ProblemException.Invalid("cep", "CEP deve ter 8 dígitos.");

        RequireLookupsEnabled(settings);
        var client = httpFactory.CreateClient("ExternalLookups");

        // Primary: BrasilAPI v2
        try
        {
            using var brResp = await client.GetAsync($"{settings.BrasilApiUrl}/cep/v2/{digits}", ct);
            if (brResp.StatusCode == System.Net.HttpStatusCode.NotFound)
                throw ProblemException.NotFound("CEP não encontrado.");
            if (brResp.IsSuccessStatusCode)
            {
                using var doc = await JsonDocument.ParseAsync(await brResp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                var root = doc.RootElement;
                string? ibge = null;
                if (root.TryGetProperty("ibge", out var ibgeProp))
                {
                    if (ibgeProp.ValueKind == JsonValueKind.Object && ibgeProp.TryGetProperty("city", out var cityCode))
                        ibge = cityCode.ValueKind == JsonValueKind.String ? cityCode.GetString() : cityCode.ToString();
                    else if (ibgeProp.ValueKind == JsonValueKind.String)
                        ibge = ibgeProp.GetString();
                }
                return Results.Ok(new CepLookupResponse(
                    digits,
                    GetStr(root, "street"),
                    GetStr(root, "neighborhood"),
                    GetStr(root, "city"),
                    GetStr(root, "state"),
                    ibge));
            }
        }
        catch (ProblemException) { throw; }
        catch { /* fallback to ViaCEP */ }

        // Fallback: ViaCEP
        try
        {
            using var resp = await client.GetAsync($"{settings.ViaCepUrl}/ws/{digits}/json/", ct);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                throw ProblemException.NotFound("CEP não encontrado.");
            if (!resp.IsSuccessStatusCode)
                throw ProblemException.Unavailable("lookup_unavailable", "Serviço de CEP indisponível", "Não foi possível consultar o CEP no momento.");

            using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var root = doc.RootElement;
            if (root.TryGetProperty("erro", out var err) &&
                (err.ValueKind == JsonValueKind.True || (err.ValueKind == JsonValueKind.String && err.GetString() == "true")))
            {
                throw ProblemException.NotFound("CEP não encontrado.");
            }

            return Results.Ok(new CepLookupResponse(
                digits,
                GetStr(root, "logradouro"),
                GetStr(root, "bairro"),
                GetStr(root, "localidade"),
                GetStr(root, "uf"),
                GetStr(root, "ibge")));
        }
        catch (ProblemException) { throw; }
        catch
        {
            throw ProblemException.Unavailable("lookup_unavailable", "Serviço de CEP indisponível", "Não foi possível consultar o CEP no momento.");
        }
    }

    private static async Task<IResult> LookupCnpjAsync(string cnpj, AppSettings settings, IHttpClientFactory httpFactory, CancellationToken ct)
    {
        var normalized = DocumentValidator.NormalizeCnpj(cnpj);
        if (!DocumentValidator.IsValidCnpj(normalized))
            throw ProblemException.Invalid("cnpj", "CNPJ inválido.");

        RequireLookupsEnabled(settings);
        var cacheKey = $"{settings.BrasilApiUrl}|{normalized}";
        if (CnpjCache.TryGetValue(cacheKey, out var cached))
            return Results.Json(cached, AppJsonContext.Default.JsonObject);

        var client = httpFactory.CreateClient("ExternalLookups");
        try
        {
            using var resp = await client.GetAsync($"{settings.BrasilApiUrl}/cnpj/v1/{normalized}", ct);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                throw ProblemException.NotFound("CNPJ não encontrado.");
            if (!resp.IsSuccessStatusCode)
                throw ProblemException.Unavailable("lookup_unavailable", "Serviço de CNPJ indisponível", "Não foi possível consultar o CNPJ no momento.");

            using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var root = doc.RootElement;

            var streetType = GetStr(root, "descricao_tipo_de_logradouro");
            var streetRaw = GetStr(root, "logradouro");
            var street = string.IsNullOrWhiteSpace(streetType)
                ? streetRaw
                : string.IsNullOrWhiteSpace(streetRaw) ? streetType : $"{streetType} {streetRaw}";

            string? ibge = null;
            if (root.TryGetProperty("codigo_municipio_ibge", out var ibgeEl) && ibgeEl.ValueKind != JsonValueKind.Null)
                ibge = ibgeEl.ValueKind == JsonValueKind.String ? ibgeEl.GetString() : ibgeEl.ToString();

            JsonObject? cnaeObj = null;
            if (root.TryGetProperty("cnae_fiscal", out var cnaeEl) && cnaeEl.ValueKind != JsonValueKind.Null)
            {
                var cnaeCode = cnaeEl.ValueKind == JsonValueKind.String ? cnaeEl.GetString() : cnaeEl.ToString();
                if (!string.IsNullOrWhiteSpace(cnaeCode))
                {
                    cnaeObj = new JsonObject
                    {
                        ["code"] = cnaeCode,
                        ["description"] = GetStr(root, "cnae_fiscal_descricao"),
                    };
                }
            }

            var result = new JsonObject
            {
                ["cnpj"] = DocumentValidator.NormalizeCnpj(GetStr(root, "cnpj") ?? normalized),
                ["legalName"] = GetStr(root, "razao_social"),
                ["tradeName"] = GetStr(root, "nome_fantasia"),
                ["status"] = GetStr(root, "descricao_situacao_cadastral"),
                ["openedAt"] = GetStr(root, "data_inicio_atividade"),
                ["cnae"] = cnaeObj,
                ["email"] = GetStr(root, "email"),
                ["phone"] = GetStr(root, "ddd_telefone_1"),
                ["address"] = new JsonObject
                {
                    ["zipCode"] = GetStr(root, "cep"),
                    ["street"] = street,
                    ["number"] = GetStr(root, "numero"),
                    ["complement"] = GetStr(root, "complemento"),
                    ["district"] = GetStr(root, "bairro"),
                    ["city"] = GetStr(root, "municipio"),
                    ["cityIbgeCode"] = ibge,
                    ["state"] = GetStr(root, "uf"),
                },
            };

            CnpjCache[cacheKey] = result;
            return Results.Json(result, AppJsonContext.Default.JsonObject);
        }
        catch (ProblemException) { throw; }
        catch
        {
            throw ProblemException.Unavailable("lookup_unavailable", "Serviço de CNPJ indisponível", "Não foi possível consultar o CNPJ no momento.");
        }
    }

    private static async Task<IResult> LookupIbgeCitiesAsync(HttpContext ctx, AppSettings settings, IHttpClientFactory httpFactory, CancellationToken ct)
    {
        await AuthHelpers.AuthenticateAsync(ctx, ct);
        var uf = (ctx.Request.Query["state"].FirstOrDefault() ?? string.Empty).Trim().ToUpperInvariant();
        if (!ValidStates.Contains(uf))
            throw ProblemException.Invalid("state", "UF inválida.");

        RequireLookupsEnabled(settings);
        var cacheKey = $"{settings.IbgeUrl}|{uf}";
        if (CitiesCache.TryGetValue(cacheKey, out var cached))
            return Results.Ok(cached);

        var client = httpFactory.CreateClient("ExternalLookups");
        try
        {
            using var resp = await client.GetAsync($"{settings.IbgeUrl}/api/v1/localidades/estados/{uf}/municipios?orderBy=nome", ct);
            if (!resp.IsSuccessStatusCode)
                throw ProblemException.Unavailable("lookup_unavailable", "Serviço IBGE indisponível", "Não foi possível consultar municípios.");

            using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var list = new List<IbgeCityResponse>();
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var code = item.TryGetProperty("id", out var idProp) ? idProp.ToString() : string.Empty;
                var name = GetStr(item, "nome") ?? string.Empty;
                list.Add(new IbgeCityResponse(code, name, uf));
            }

            var arr = list.OrderBy(c => c.Name, StringComparer.Ordinal).ToArray();
            CitiesCache[cacheKey] = arr;
            return Results.Ok(arr);
        }
        catch (ProblemException) { throw; }
        catch
        {
            throw ProblemException.Unavailable("lookup_unavailable", "Serviço IBGE indisponível", "Não foi possível consultar municípios.");
        }
    }

    private static async Task<IResult> LookupBanksAsync(HttpContext ctx, AppSettings settings, IHttpClientFactory httpFactory, CancellationToken ct)
    {
        await AuthHelpers.AuthenticateAsync(ctx, ct);
        RequireLookupsEnabled(settings);
        var cacheKey = settings.BrasilApiUrl;
        if (BanksCache.TryGetValue(cacheKey, out var cached))
            return Results.Ok(cached);

        var client = httpFactory.CreateClient("ExternalLookups");
        try
        {
            using var resp = await client.GetAsync($"{settings.BrasilApiUrl}/banks/v1", ct);
            if (!resp.IsSuccessStatusCode)
                throw ProblemException.Unavailable("lookup_unavailable", "Serviço de bancos indisponível", "Não foi possível consultar bancos.");

            using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var list = new List<BankLookupResponse>();
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (!item.TryGetProperty("code", out var codeProp) || codeProp.ValueKind != JsonValueKind.Number) continue;
                var code = codeProp.GetInt32().ToString("D3");
                var name = GetStr(item, "name") ?? GetStr(item, "fullName") ?? string.Empty;
                var fullName = GetStr(item, "fullName") ?? name;
                var ispb = GetStr(item, "ispb") ?? string.Empty;
                if (name.Length > 0) list.Add(new BankLookupResponse(code, name, fullName, ispb));
            }

            var arr = list.OrderBy(b => b.Code, StringComparer.Ordinal).ToArray();
            BanksCache[cacheKey] = arr;
            return Results.Ok(arr);
        }
        catch (ProblemException) { throw; }
        catch
        {
            throw ProblemException.Unavailable("lookup_unavailable", "Serviço de bancos indisponível", "Não foi possível consultar bancos.");
        }
    }

    private static string? GetStr(JsonElement root, string name) =>
        root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;
}
