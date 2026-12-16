using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Settings;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Fiscal;

/// <summary>An answer of the ACBr API other than 2xx</summary>
public sealed class AcbrException(int status, string code, string message) : Exception($"ACBr API {status} {code}: {message}")
{
    public int Status => status;
    public string Code => code;
    public string Text => message;
}

/// <summary>A municipality without NFS-e at the ACBr API</summary>
public sealed class CityNotServedException() : Exception("city not served");

// ---- the empresa of a company and its configuration

public sealed record AcbrAddress(
    [property: JsonPropertyName("logradouro")] string Street,
    [property: JsonPropertyName("numero")] string Number,
    [property: JsonPropertyName("complemento"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] string? Complement,
    [property: JsonPropertyName("bairro")] string District,
    [property: JsonPropertyName("codigo_municipio")] string CityCode,
    [property: JsonPropertyName("cidade"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] string? City,
    [property: JsonPropertyName("uf")] string State,
    [property: JsonPropertyName("codigo_pais")] string Country,
    [property: JsonPropertyName("pais")] string CountryName,
    [property: JsonPropertyName("cep")] string ZipCode);

/// <summary>A company as the ACBr API keeps it</summary>
public sealed record Empresa(
    [property: JsonPropertyName("cpf_cnpj")] string Cnpj,
    [property: JsonPropertyName("inscricao_estadual"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] string? StateRegistration,
    [property: JsonPropertyName("inscricao_municipal"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] string? MunicipalRegistration,
    [property: JsonPropertyName("nome_razao_social")] string LegalName,
    [property: JsonPropertyName("nome_fantasia"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] string? TradeName,
    [property: JsonPropertyName("fone"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] string? Phone,
    [property: JsonPropertyName("email")] string Email,
    [property: JsonPropertyName("endereco")] AcbrAddress Address);

/// <summary>The configuration of the NF-e of an empresa</summary>
public sealed record ConfigNfe([property: JsonPropertyName("CRT")] int Crt, [property: JsonPropertyName("ambiente")] string Environment);

/// <summary>The código de segurança do contribuinte of the NFC-e</summary>
public sealed record Csc([property: JsonPropertyName("id_csc")] int Id, [property: JsonPropertyName("csc")] string Code);

/// <summary>
/// The configuration of the NFC-e of an empresa: the CSC of the SEFAZ (QR code version 2), or id 0
/// and "" (version 3, NT 2025.001, without CSC)
/// </summary>
public sealed record ConfigNfce(
    [property: JsonPropertyName("CRT")] int Crt,
    [property: JsonPropertyName("ambiente")] string Environment,
    [property: JsonPropertyName("sefaz")] Csc Sefaz);

/// <summary>The tax regime of the NFS-e</summary>
public sealed record RegTrib(
    [property: JsonPropertyName("opSimpNac")] int OpSimpNac,
    [property: JsonPropertyName("regApTribSN"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? RegApTribSn,
    [property: JsonPropertyName("regEspTrib")] int RegEspTrib);

/// <summary>The login of the prefecture, for the cities that do not take the certificate</summary>
public sealed class Prefecture
{
    [JsonPropertyName("login"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? Login { get; set; }

    [JsonPropertyName("senha"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? Password { get; set; }

    [JsonPropertyName("token"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? Token { get; set; }
}

/// <summary>The configuration of the NFS-e of an empresa: the ACBr API numbers the DPS</summary>
public sealed record ConfigNfse(
    [property: JsonPropertyName("regTrib")] RegTrib RegTrib,
    [property: JsonPropertyName("prefeitura"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Prefecture? Prefecture,
    [property: JsonPropertyName("numeracao_automatica")] bool AutoNumber,
    [property: JsonPropertyName("ambiente")] string Environment);

/// <summary>What the ACBr API answers of a certificate</summary>
public sealed class AcbrCertificate
{
    [JsonPropertyName("serial_number")] public string Serial { get; set; } = "";
    [JsonPropertyName("issuer_name")] public string Issuer { get; set; } = "";
    [JsonPropertyName("not_valid_before")] public DateTime ValidFrom { get; set; }
    [JsonPropertyName("not_valid_after")] public DateTime ValidUntil { get; set; }
    [JsonPropertyName("thumbprint")] public string Thumbprint { get; set; } = "";
    [JsonPropertyName("subject_name")] public string Subject { get; set; } = "";
    [JsonPropertyName("cpf_cnpj")] public string Cnpj { get; set; } = "";
    [JsonPropertyName("nome_razao_social")] public string Name { get; set; } = "";
}

/// <summary>What the NFS-e of a municipality needs: its provider, environments and credentials</summary>
public sealed class AcbrCity
{
    [JsonPropertyName("codigo_ibge")] public string IbgeCode { get; set; } = "";
    [JsonPropertyName("uf")] public string State { get; set; } = "";
    [JsonPropertyName("municipio")] public string Name { get; set; } = "";
    [JsonPropertyName("provedor")] public string Provider { get; set; } = "";
    [JsonPropertyName("ambientes")] public List<string> Environments { get; set; } = [];
    [JsonPropertyName("credenciais")] public List<string> Credentials { get; set; } = [];
}

/// <summary>A message of the SEFAZ or of the prefecture about a document</summary>
public sealed class AcbrMessage
{
    [JsonPropertyName("codigo")] public string Code { get; set; } = "";
    [JsonPropertyName("descricao")] public string Description { get; set; } = "";

    [JsonPropertyName("correcao"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? Correction { get; set; }
}

public sealed class AcbrDps
{
    [JsonPropertyName("serie")] public string Series { get; set; } = "";
    [JsonPropertyName("nDPS")] public string Number { get; set; } = "";
}

/// <summary>A nota of the ACBr API: status processando, autorizada, negada, cancelada, substituida or erro</summary>
public sealed class AcbrNfse
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("status")] public string Status { get; set; } = "";
    [JsonPropertyName("numero")] public string Number { get; set; } = "";
    [JsonPropertyName("codigo_verificacao")] public string VerificationCode { get; set; } = "";
    [JsonPropertyName("link_url")] public string LinkUrl { get; set; } = "";
    [JsonPropertyName("data_emissao")] public string IssuedAt { get; set; } = "";
    [JsonPropertyName("mensagens")] public List<AcbrMessage>? Messages { get; set; }
    [JsonPropertyName("DPS")] public AcbrDps? Dps { get; set; }
}

/// <summary>The cancelamento of an NFS-e: pendente, concluido, rejeitado or erro</summary>
public sealed class AcbrCancellation
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("status")] public string Status { get; set; } = "";
    [JsonPropertyName("mensagens")] public List<AcbrMessage>? Messages { get; set; }
}

/// <summary>
/// An answer of the SEFAZ: the authorization of an NF-e or its cancellation, with status
/// pendente, registrado, rejeitado or erro
/// </summary>
public sealed class AcbrEvent
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("status")] public string Status { get; set; } = "";
    [JsonPropertyName("codigo_status")] public int StatusCode { get; set; }
    [JsonPropertyName("motivo_status")] public string Reason { get; set; } = "";
    [JsonPropertyName("codigo_mensagem")] public int MessageCode { get; set; }
    [JsonPropertyName("mensagem")] public string Message { get; set; } = "";

    /// <summary>Of a registered event (a CC-e, an inutilização)</summary>
    [JsonPropertyName("numero_protocolo")] public string Protocol { get; set; } = "";

    [JsonPropertyName("numero_sequencial")] public int Sequence { get; set; }

    /// <summary>What the SEFAZ said: the status and its reason, and the message to the issuer</summary>
    public List<AcbrMessage> Messages()
    {
        var list = new List<AcbrMessage>();
        if (!string.IsNullOrEmpty(Reason))
        {
            list.Add(new AcbrMessage { Code = StatusCode.ToString(), Description = Reason });
        }
        if (!string.IsNullOrEmpty(Message))
        {
            list.Add(new AcbrMessage { Code = MessageCode.ToString(), Description = Message });
        }
        return list;
    }
}

/// <summary>
/// An NF-e of the ACBr API (a Dfe): status pendente, autorizado, rejeitado, denegado, cancelado
/// or erro; the answer of the SEFAZ in autorizacao
/// </summary>
public sealed class AcbrNfe
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("status")] public string Status { get; set; } = "";
    [JsonPropertyName("serie")] public int Series { get; set; }
    [JsonPropertyName("numero")] public int Number { get; set; }
    [JsonPropertyName("chave")] public string Key { get; set; } = "";
    [JsonPropertyName("data_emissao")] public string IssuedAt { get; set; } = "";
    [JsonPropertyName("autorizacao")] public AcbrEvent? Authorization { get; set; }
}

/// <summary>
/// The client of the ACBr API (docs/11 §2): the account of decisao.net, where every company is an
/// empresa with its certificate. The OAuth token lasts 30 days and its endpoint takes 4 requests
/// an hour, so it is kept in acbr_token (sealed), shared by the replicas, and asked again only a
/// day before its end or after a 401.
/// </summary>
public sealed partial class Acbr(AppSettings settings, IServiceScopeFactory scopes, Sealer sealer, ILogger<Acbr> log)
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, PropertyNameCaseInsensitive = false,
        TypeInfoResolver = Common.Json.ApiJsonContext.Default,
    };

    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly ConcurrentDictionary<string, (AcbrCity? City, DateTime At)> cities = new();
    private string token = "";
    private DateTime expires;

    /// <summary>How long a 429 waits at most, in seconds; the tests shorten it</summary>
    public static int MaxRetryAfter { get; set; } = 5;

    /// <summary>False when the emission is off (no credentials)</summary>
    public bool Enabled => settings.AcbrClientId.Length > 0 && settings.AcbrClientSecret.Length > 0;

    /// <summary>503 fiscal_unavailable: no account of the ACBr API</summary>
    public static ProblemException Unavailable() => new Problem(503, "fiscal_unavailable", "Emissão fiscal indisponível",
        "A emissão de notas fiscais não está disponível no momento. Fale com o suporte.").ToException();

    /// <summary>Nothing when the emission is on; 503 otherwise</summary>
    public void Require()
    {
        if (!Enabled)
        {
            throw Unavailable();
        }
    }

    public static bool IsNotFound(Exception e) => e is AcbrException { Status: 404 };

    /// <summary>
    /// The error of the ACBr API as the clients read it: what it refused (4xx) is 422 with its
    /// message; no credits is 503; the rest is 502
    /// </summary>
    public Exception Problem(Exception error)
    {
        switch (error)
        {
            case ProblemException or OperationCanceledException:
                return error;
            case AcbrException { Status: 402 } e:
                log.LogError("ACBr API: no credits ({Code}: {Message})", e.Code, e.Text);
                return new Problem(503, "fiscal_credits_exhausted", "Emissão fiscal indisponível",
                    "A emissão de notas está suspensa no momento. Fale com o suporte.").ToException();
            case AcbrException { Status: >= 400 and < 500 and not 401 and not 429 } e:
                return new Problem(422, "fiscal_rejected", "Recusado pela ACBr API", e.Text).ToException();
            case AcbrException e:
                log.LogWarning("ACBr API {Status} {Code}: {Message}", e.Status, e.Code, e.Text);
                return new Problem(502, "fiscal_provider_error", "Falha na ACBr API",
                    "O serviço de emissão não respondeu como esperado. Tente de novo em instantes.").ToException();
            default:
                log.LogWarning(error, "ACBr API");
                return new Problem(502, "fiscal_provider_error", "Falha na ACBr API",
                    "O serviço de emissão não respondeu. Tente de novo em instantes.").ToException();
        }
    }

    /// <summary>
    /// Reads the body of an error: {"error": {"code", "message", "errors": [{"message"}]}}, or a
    /// message at the top
    /// </summary>
    private static AcbrException ErrorOf(int status, byte[] data)
    {
        var (code, message) = ("", "");
        try
        {
            if (JsonNode.Parse(data) is JsonObject body)
            {
                if (body["error"] is JsonObject error)
                {
                    code = (error["code"] as JsonValue)?.ToString() ?? "";
                    var parts = new List<string>();
                    if (((error["message"] as JsonValue)?.ToString() ?? "").Trim() is { Length: > 0 } m)
                    {
                        parts.Add(m);
                    }
                    foreach (var x in error["errors"] as JsonArray ?? [])
                    {
                        if (((x?["message"] as JsonValue)?.ToString() ?? "").Trim() is { Length: > 0 } each)
                        {
                            parts.Add(each);
                        }
                    }
                    message = string.Join(" ", parts);
                }
                if (message.Length == 0)
                {
                    message = ($"{(body["message"] as JsonValue)?.ToString()} {(body["detail"] as JsonValue)?.ToString()}").Trim();
                }
            }
        }
        catch (JsonException)
        {
        }
        if (message.Length == 0)
        {
            var text = Encoding.UTF8.GetString(data).Trim();
            message = text.Length > 300 ? text[..300] : text;
        }
        if (message.Length == 0)
        {
            message = Microsoft.AspNetCore.WebUtilities.ReasonPhrases.GetReasonPhrase(status);
        }
        return new AcbrException(status, code, message);
    }

    /// <summary>
    /// The token: the one in memory, the one of acbr_token, or a new one. stale is a token the
    /// API refused, never used again. The call for a token holds no connection of the database.
    /// </summary>
    private async Task<string> Bearer(string stale, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            bool Fresh(string value, DateTime until) => value.Length > 0 && value != stale && until - DateTime.UtcNow > TimeSpan.FromHours(24);
            if (Fresh(token, expires))
            {
                return token;
            }
            await using (var scope = scopes.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                if (await db.AcbrTokens.AsNoTracking().FirstOrDefaultAsync(t => t.Id == 1, ct) is { } kept)
                {
                    try
                    {
                        var opened = sealer.Open(kept.AccessToken);
                        if (Fresh(opened, kept.ExpiresAt))
                        {
                            (token, expires) = (opened, kept.ExpiresAt);
                            return token;
                        }
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        // Sealed with another key: a new one is asked
                    }
                }
            }
            var (fresh, until) = await NewToken(ct);
            var text = sealer.Seal(fresh);
            await using (var scope = scopes.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                await db.Database.ExecuteSqlAsync($"""
                    insert into acbr_token (id, access_token, expires_at, updated_at) values (1, {text}, {until}, now())
                    on conflict (id) do update set access_token = excluded.access_token, expires_at = excluded.expires_at, updated_at = now()
                    """, CancellationToken.None);
            }
            (token, expires) = (fresh, until);
            return token;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Asks the endpoint of tokens (client_credentials)</summary>
    private async Task<(string Token, DateTime Expires)> NewToken(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, settings.AcbrAuthUrl)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials", ["client_id"] = settings.AcbrClientId, ["client_secret"] = settings.AcbrClientSecret,
                ["scope"] = "empresa nfe nfse",
            }),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await Http.SendAsync(request, ct);
        var data = await response.Content.ReadAsByteArrayAsync(ct);
        if ((int)response.StatusCode != 200)
        {
            // The body of a refused token says why (invalid_client), never the secret
            throw new HttpRequestException($"ACBr token: {(int)response.StatusCode} {Encoding.UTF8.GetString(data).Trim()}");
        }
        JsonNode? body;
        try
        {
            body = JsonNode.Parse(data);
        }
        catch (JsonException)
        {
            body = null;
        }
        var access = (body?["access_token"] as JsonValue)?.ToString() ?? "";
        if (access.Length == 0)
        {
            throw new HttpRequestException("ACBr token: no access_token in the answer");
        }
        var seconds = body?["expires_in"] is JsonValue v && v.TryGetValue<long>(out var n) && n > 0 ? n : 30L * 24 * 3600;
        return (access, DateTime.UtcNow.AddSeconds(seconds));
    }

    // A CPF, or a CNPJ (alphanumeric from July 2026)
    [GeneratedRegex("^[0-9A-Z]{14}$|^[0-9]{11}$")]
    private static partial Regex CnpjLike();

    /// <summary>The path without the CNPJ of the company, for the log</summary>
    private static string Redact(string path) => string.Join("/", path.Split('/').Select(p => CnpjLike().IsMatch(p) ? "{cpf_cnpj}" : p));

    /// <summary>
    /// Sends a request with JSON (or none) and answers the body. A 401 asks a new token once; a
    /// 429 waits for its Retry-After (up to 5 s) once.
    /// </summary>
    private async Task<byte[]> Send(HttpMethod method, string path, object? body, bool raw, CancellationToken ct)
    {
        var payload = body is null ? null : body as byte[] ?? JsonSerializer.SerializeToUtf8Bytes(body, Json.GetTypeInfo(body.GetType()));
        var stale = "";
        for (var attempt = 0; ; attempt++)
        {
            var bearer = await Bearer(stale, ct);
            using var request = new HttpRequestMessage(method, settings.AcbrBaseUrl + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            request.Headers.Accept.ParseAdd(raw ? "*/*" : "application/json");
            if (payload is not null)
            {
                request.Content = new ByteArrayContent(payload);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            }
            using var response = await Http.SendAsync(request, ct);
            var data = await response.Content.ReadAsByteArrayAsync(ct);
            var status = (int)response.StatusCode;
            if (status == 401 && attempt == 0)
            {
                stale = bearer;
                continue;
            }
            if (status == 429 && attempt == 0)
            {
                var wait = int.TryParse(response.Headers.TryGetValues("Retry-After", out var values) ? values.FirstOrDefault() : null, out var s)
                    ? s
                    : 1;
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(Math.Max(wait, 1), Math.Max(MaxRetryAfter, 0))), ct);
                continue;
            }
            if (status >= 300)
            {
                var error = ErrorOf(status, data);
                log.LogInformation("ACBr API {Method} {Path}: {Status} {Code}", method.Method, Redact(path), error.Status, error.Code);
                throw error;
            }
            return data;
        }
    }

    private async Task<T> Call<T>(HttpMethod method, string path, object? body, CancellationToken ct) where T : new()
    {
        var data = await Send(method, path, body, false, ct);
        return data.AsSpan().Trim(" \t\r\n"u8).Length == 0 ? new T() : Common.Json.JsonConventions.Deserialize<T>(data.AsSpan(), Json) ?? new T();
    }

    private static string Escape(string id) => Uri.EscapeDataString(id);

    /// <summary>Writes the empresa: PUT replaces it, POST creates it when it is not there yet</summary>
    public async Task SaveEmpresa(Empresa e, CancellationToken ct = default)
    {
        try
        {
            await Send(HttpMethod.Put, "/empresas/" + e.Cnpj, e, false, ct);
        }
        catch (AcbrException error) when (error.Status == 404)
        {
            await Send(HttpMethod.Post, "/empresas", e, false, ct);
        }
    }

    public Task ConfigureNfe(string cnpj, ConfigNfe c, CancellationToken ct = default) =>
        Send(HttpMethod.Put, $"/empresas/{cnpj}/nfe", c, false, ct);

    public Task ConfigureNfce(string cnpj, ConfigNfce c, CancellationToken ct = default) =>
        Send(HttpMethod.Put, $"/empresas/{cnpj}/nfce", c, false, ct);

    public Task ConfigureNfse(string cnpj, ConfigNfse c, CancellationToken ct = default) =>
        Send(HttpMethod.Put, $"/empresas/{cnpj}/nfse", c, false, ct);

    /// <summary>Sends the A1 (.pfx) and its password; neither is kept here</summary>
    public Task<AcbrCertificate> PutCertificate(string cnpj, byte[] pfx, string password, CancellationToken ct = default) =>
        Call<AcbrCertificate>(HttpMethod.Put, $"/empresas/{cnpj}/certificado",
            new Dictionary<string, string> { ["certificado"] = Convert.ToBase64String(pfx), ["password"] = password }, ct);

    /// <summary>Removes the certificate (none is fine)</summary>
    public async Task DeleteCertificate(string cnpj, CancellationToken ct = default)
    {
        try
        {
            await Send(HttpMethod.Delete, $"/empresas/{cnpj}/certificado", null, false, ct);
        }
        catch (AcbrException e) when (e.Status == 404)
        {
        }
    }

    /// <summary>The municipality of the IBGE code, kept a day; <see cref="CityNotServedException"/> when it has no NFS-e</summary>
    public async Task<AcbrCity> City(string ibge, CancellationToken ct = default)
    {
        if (cities.TryGetValue(ibge, out var kept) && DateTime.UtcNow - kept.At < TimeSpan.FromHours(24))
        {
            return kept.City ?? throw new CityNotServedException();
        }
        try
        {
            var city = await Call<AcbrCity>(HttpMethod.Get, "/nfse/cidades/" + Escape(ibge), null, ct);
            (city.Environments, city.Credentials) = (city.Environments ?? [], city.Credentials ?? []);
            cities[ibge] = (city, DateTime.UtcNow);
            return city;
        }
        catch (AcbrException e) when (e.Status == 404)
        {
            cities[ibge] = (null, DateTime.UtcNow);
            throw new CityNotServedException();
        }
    }

    /// <summary>Forgets the cities kept (the tests change what the fake serves)</summary>
    public void ForgetCities() => cities.Clear();

    // ---- the NFS-e (docs/11 §6)

    /// <summary>Sends a DPS (POST /nfse/dps)</summary>
    public Task<AcbrNfse> IssueNfse(JsonNode dps, CancellationToken ct = default) =>
        Call<AcbrNfse>(HttpMethod.Post, "/nfse/dps", Encoding.UTF8.GetBytes(dps.ToJsonString(Json)), ct);

    /// <summary>The nota as the ACBr API has it now</summary>
    public Task<AcbrNfse> Nfse(string id, CancellationToken ct = default) => Call<AcbrNfse>(HttpMethod.Get, "/nfse/" + Escape(id), null, ct);

    /// <summary>Asks the cancellation (the code only where the prefecture asks one)</summary>
    public Task<AcbrCancellation> CancelNfse(string id, string code, string reason, CancellationToken ct = default)
    {
        var body = new Dictionary<string, string> { ["motivo"] = reason };
        if (code.Length > 0)
        {
            body["codigo"] = code;
        }
        return Call<AcbrCancellation>(HttpMethod.Post, $"/nfse/{Escape(id)}/cancelamento", body, ct);
    }

    /// <summary>The state of the cancellation asked</summary>
    public Task<AcbrCancellation> NfseCancellation(string id, CancellationToken ct = default) =>
        Call<AcbrCancellation>(HttpMethod.Get, $"/nfse/{Escape(id)}/cancelamento", null, ct);

    /// <summary>The PDF (DANFE, DANFSe) or the XML of an authorized nota; kind is "nfe" or "nfse"</summary>
    public Task<byte[]> File(string kind, string id, string what, CancellationToken ct = default) =>
        Send(HttpMethod.Get, $"/{kind}/{Escape(id)}/{what}", null, true, ct);

    /// <summary>Sends the nota by e-mail (no address: the one of the customer)</summary>
    public Task Email(string kind, string id, IReadOnlyList<string> emails, CancellationToken ct = default) =>
        Send(HttpMethod.Post, $"/{kind}/{Escape(id)}/email",
            new Dictionary<string, object> { ["destinatarios"] = emails.Select(e => new Dictionary<string, string> { ["email"] = e }).ToList() },
            false, ct);

    // ---- the NF-e

    /// <summary>Sends an NF-e (POST /nfe) or an NFC-e (POST /nfce); kind is "nfe" or "nfce"</summary>
    public Task<AcbrNfe> IssueNfe(string kind, JsonNode body, CancellationToken ct = default) =>
        Call<AcbrNfe>(HttpMethod.Post, "/" + kind, Encoding.UTF8.GetBytes(body.ToJsonString(Json)), ct);

    /// <summary>The NF-e (or NFC-e) as the ACBr API has it now</summary>
    public Task<AcbrNfe> Nfe(string kind, string id, CancellationToken ct = default) =>
        Call<AcbrNfe>(HttpMethod.Get, $"/{kind}/{Escape(id)}", null, ct);

    /// <summary>Asks the SEFAZ the cancellation, with the justificativa (15 to 255 characters)</summary>
    public Task<AcbrEvent> CancelNfe(string kind, string id, string reason, CancellationToken ct = default) =>
        Call<AcbrEvent>(HttpMethod.Post, $"/{kind}/{Escape(id)}/cancelamento", new Dictionary<string, string> { ["justificativa"] = reason }, ct);

    /// <summary>The state of the cancellation asked</summary>
    public Task<AcbrEvent> NfeCancellation(string kind, string id, CancellationToken ct = default) =>
        Call<AcbrEvent>(HttpMethod.Get, $"/{kind}/{Escape(id)}/cancelamento", null, ct);

    /// <summary>Asks a carta de correção of an authorized NF-e</summary>
    public Task<AcbrEvent> CorrectNfe(string id, string text, CancellationToken ct = default) =>
        Call<AcbrEvent>(HttpMethod.Post, $"/nfe/{Escape(id)}/carta-correcao", new Dictionary<string, string> { ["correcao"] = text }, ct);

    /// <summary>An event of an NF-e (a CC-e) as the ACBr API has it now</summary>
    public Task<AcbrEvent> NfeEvent(string id, CancellationToken ct = default) =>
        Call<AcbrEvent>(HttpMethod.Get, "/nfe/eventos/" + Escape(id), null, ct);

    /// <summary>Asks the inutilização of numbers of NF-e (POST /nfe/inutilizacoes) or NFC-e (POST /nfce/inutilizacoes)</summary>
    public Task<AcbrEvent> Inutilize(string kind, object body, CancellationToken ct = default) =>
        Call<AcbrEvent>(HttpMethod.Post, $"/{kind}/inutilizacoes", body, ct);

    /// <summary>An inutilização as the ACBr API has it now</summary>
    public Task<AcbrEvent> Inutilization(string kind, string id, CancellationToken ct = default) =>
        Call<AcbrEvent>(HttpMethod.Get, $"/{kind}/inutilizacoes/" + Escape(id), null, ct);

    /// <summary>The PDF or the XML of an event; path is "/nfe/eventos/", "/nfe/inutilizacoes/" or "/nfce/inutilizacoes/"</summary>
    public Task<byte[]> EventFile(string path, string id, string what, CancellationToken ct = default) =>
        Send(HttpMethod.Get, path + Escape(id) + "/" + what, null, true, ct);
}
