using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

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
    [property: JsonPropertyName("name")] string Name);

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
    private static BankLookupResponse[]? _banksCache;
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

    private static async Task<IResult> LookupCepAsync(string cep, IHttpClientFactory httpFactory, CancellationToken ct)
    {
        var digits = DocumentValidator.DigitsOnly(cep);
        if (digits.Length != 8)
            throw ProblemException.Invalid("cep", "CEP deve ter 8 dígitos.");

        var client = httpFactory.CreateClient("ExternalLookups");
        using var resp = await client.GetAsync($"https://viacep.com.br/ws/{digits}/json/", ct);
        if (!resp.IsSuccessStatusCode) throw ProblemException.NotFound("CEP não encontrado.");

        using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var root = doc.RootElement;
        if (root.TryGetProperty("erro", out var err) && err.ValueKind == JsonValueKind.True)
            throw ProblemException.NotFound("CEP não encontrado.");

        return Results.Ok(new CepLookupResponse(
            digits,
            GetStr(root, "logradouro"),
            GetStr(root, "bairro"),
            GetStr(root, "localidade"),
            GetStr(root, "uf"),
            GetStr(root, "ibge")));
    }

    private static async Task<IResult> LookupCnpjAsync(string cnpj, IHttpClientFactory httpFactory, CancellationToken ct)
    {
        var normalized = DocumentValidator.NormalizeCnpj(cnpj);
        if (!DocumentValidator.IsValidCnpj(normalized))
            throw ProblemException.Invalid("cnpj", "CNPJ inválido.");

        var client = httpFactory.CreateClient("ExternalLookups");
        using var resp = await client.GetAsync($"https://brasilapi.com.br/api/cnpj/v1/{normalized}", ct);
        if (!resp.IsSuccessStatusCode) throw ProblemException.NotFound("CNPJ não encontrado.");

        var raw = await resp.Content.ReadAsStringAsync(ct);
        return Results.Text(raw, "application/json");
    }

    private static async Task<IResult> LookupIbgeCitiesAsync(HttpContext ctx, IHttpClientFactory httpFactory, CancellationToken ct)
    {
        await AuthHelpers.AuthenticateAsync(ctx, ct);
        var uf = (ctx.Request.Query["state"].FirstOrDefault() ?? string.Empty).Trim().ToUpperInvariant();
        if (!ValidStates.Contains(uf))
            throw ProblemException.Invalid("state", "UF inválida.");

        if (CitiesCache.TryGetValue(uf, out var cached))
            return Results.Ok(cached);

        var client = httpFactory.CreateClient("ExternalLookups");
        using var resp = await client.GetAsync($"https://servicodados.ibge.gov.br/api/v1/localidades/estados/{uf}/municipios?orderBy=nome", ct);
        resp.EnsureSuccessStatusCode();

        using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var list = new List<IbgeCityResponse>();
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var code = item.TryGetProperty("id", out var idProp) ? idProp.ToString() : string.Empty;
            var name = GetStr(item, "nome") ?? string.Empty;
            list.Add(new IbgeCityResponse(code, name, uf));
        }

        var arr = list.ToArray();
        CitiesCache[uf] = arr;
        return Results.Ok(arr);
    }

    private static async Task<IResult> LookupBanksAsync(HttpContext ctx, IHttpClientFactory httpFactory, CancellationToken ct)
    {
        await AuthHelpers.AuthenticateAsync(ctx, ct);
        if (_banksCache is not null)
            return Results.Ok(_banksCache);

        var client = httpFactory.CreateClient("ExternalLookups");
        using var resp = await client.GetAsync("https://brasilapi.com.br/api/banks/v1", ct);
        resp.EnsureSuccessStatusCode();

        using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var list = new List<BankLookupResponse>();
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (!item.TryGetProperty("code", out var codeProp) || codeProp.ValueKind != JsonValueKind.Number) continue;
            var code = codeProp.GetInt32().ToString("D3");
            var name = GetStr(item, "fullName") ?? GetStr(item, "name") ?? string.Empty;
            if (name.Length > 0) list.Add(new BankLookupResponse(code, name));
        }

        _banksCache = list.OrderBy(b => b.Code, StringComparer.Ordinal).ToArray();
        return Results.Ok(_banksCache);
    }

    private static string? GetStr(JsonElement root, string name) =>
        root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;
}
