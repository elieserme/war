using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Decisao.Api.Tests.Infrastructure;

/// <summary>
/// The ACBr API as the tests see it (docs/11 §2): the endpoint of tokens, the empresas, their
/// configurations and certificates, the cities of the NFS-e, the NFS-e, the NF-e and its events.
/// The password of the certificate picks the answer: "senha" a valid one of the company, "outro"
/// of another CNPJ, "vencido" expired, anything else refused. An NFS-e is processando until asked
/// (then autorizada) unless stuck; a cTribNac 990101 is refused. An NF-e is pendente until asked;
/// an item with NCM 99999999 is rejected; the NFC-e is the same at /nfce, its XML with the QR code. A text with "recusar" has its cancellation or event refused.
/// </summary>
public sealed class FakeAcbr : IAsyncDisposable
{
    public const string Client = "decisao-e2e";
    public const string Secret = "segredo-e2e";

    private sealed class Nota
    {
        public string Id = "", Reference = "", Status = "";
        public bool Stuck;
        public int Series, Number, Model = 55;

        /// <summary>The key the nota asked (infNFe.Id, the contingência off-line), else the fixed one</summary>
        public string Key = "";
    }

    private readonly WebApplication app;
    private readonly object gate = new();
    private readonly Dictionary<string, Nota> notas = [];
    private readonly Dictionary<string, Nota> nfes = [];
    private readonly HashSet<string> certificates = [];
    public Dictionary<string, JsonObject> Empresas { get; } = [];
    public Dictionary<string, JsonObject> Nfe { get; } = [];
    public Dictionary<string, JsonObject> Nfse { get; } = [];
    public Dictionary<string, JsonObject> Nfce { get; } = [];

    /// <summary>The distribution of the DF-e: the XML of each key, and the keys manifested (the XML comes only after the ciência)</summary>
    private Dictionary<string, string> DistXml { get; } = [];
    private readonly HashSet<string> manifested = [];
    private readonly Dictionary<string, string> distributions = [];
    public List<JsonObject> Sent { get; } = [];
    public int Tokens { get; private set; }
    public int Emails { get; private set; }
    /// <summary>The next requests with this token answer 401 (a token revoked)</summary>
    public string Revoked { get; set; } = "";
    public string Url { get; private set; } = "";

    public JsonObject Last
    {
        get
        {
            lock (gate)
            {
                return Sent[^1];
            }
        }
    }

    public bool HasCertificate(string cnpj)
    {
        lock (gate)
        {
            return certificates.Contains(cnpj);
        }
    }

    /// <summary>The SEFAZ has this NF-e, issued to the company, under its key</summary>
    public void Issued(string key, string xml)
    {
        lock (gate)
        {
            DistXml[key] = xml;
        }
    }

    public void Stick(bool stuck)
    {
        lock (gate)
        {
            foreach (var n in notas.Values)
            {
                n.Stuck = stuck;
            }
        }
    }

    private static Task Json(HttpContext context, int status, string json)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        return context.Response.WriteAsync(json);
    }

    private static Task Error(HttpContext context, int status, string code, string message) =>
        Json(context, status, new JsonObject { ["error"] = new JsonObject { ["code"] = code, ["message"] = message } }.ToJsonString());

    private static async Task<JsonObject> Body(HttpContext context) =>
        (await JsonNode.ParseAsync(context.Request.Body))?.AsObject() ?? [];

    private static Task File(HttpContext context, string what, string pdf, string xml)
    {
        context.Response.ContentType = what == "pdf" ? "application/pdf" : "application/xml";
        return context.Response.WriteAsync(what == "pdf" ? pdf : xml);
    }

    private string NfseView(Nota n)
    {
        var body = new JsonObject
        {
            ["id"] = n.Id, ["status"] = n.Status, ["referencia"] = n.Reference, ["ambiente"] = "homologacao", ["mensagens"] = new JsonArray(),
        };
        if (n.Status is "autorizada" or "cancelada")
        {
            (body["numero"], body["codigo_verificacao"], body["link_url"]) = ("101", "ABC123", "https://nfse.example/101");
            body["data_emissao"] = "2026-11-22T10:00:00-03:00";
            body["DPS"] = new JsonObject { ["serie"] = "1", ["nDPS"] = "7" };
        }
        return body.ToJsonString();
    }

    private static string NfeView(Nota n)
    {
        var body = new JsonObject
        {
            ["id"] = n.Id, ["status"] = n.Status, ["referencia"] = n.Reference, ["ambiente"] = "homologacao", ["modelo"] = n.Model,
            ["serie"] = n.Series, ["numero"] = n.Number,
        };
        if (n.Status is "autorizado" or "cancelado")
        {
            body["chave"] = n.Key.Length > 0 ? n.Key
                : n.Model == 65 ? "35261112345678000195650010000000011000000017" : "35261112345678000195550010000000011000000017";
            body["data_emissao"] = "2026-11-22T10:00:00-03:00";
            body["autorizacao"] = new JsonObject { ["status"] = "registrado", ["codigo_status"] = 100, ["motivo_status"] = "Autorizado o uso da NF-e" };
        }
        else if (n.Status == "rejeitado")
        {
            body["autorizacao"] = new JsonObject
            {
                ["status"] = "rejeitado", ["codigo_status"] = 778, ["motivo_status"] = "Rejeição: Informado NCM inexistente",
            };
        }
        return body.ToJsonString();
    }

    private FakeAcbr()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        app = builder.Build();
        app.MapPost("/token", async context =>
        {
            var form = await context.Request.ReadFormAsync();
            if (form["client_id"] != Client || form["client_secret"] != Secret || form["grant_type"] != "client_credentials"
                || !form["scope"].ToString().Contains("nfse", StringComparison.Ordinal))
            {
                await Json(context, 401, """{"error": "invalid_client"}""");
                return;
            }
            int n;
            lock (gate)
            {
                n = ++Tokens;
            }
            await Json(context, 200, $$"""{"access_token": "tok-{{n}}", "expires_in": 2592000, "token_type": "Bearer"}""");
        });
        // Everything else asks a token
        app.Use(async (context, next) =>
        {
            if (context.Request.Path == "/token")
            {
                await next(context);
                return;
            }
            var header = context.Request.Headers.Authorization.ToString();
            var token = header.StartsWith("Bearer ", StringComparison.Ordinal) ? header[7..] : header;
            bool revoked;
            lock (gate)
            {
                revoked = token == Revoked;
            }
            if (!token.StartsWith("tok-", StringComparison.Ordinal) || revoked)
            {
                await Error(context, 401, "Unauthorized", "Token inválido");
                return;
            }
            await next(context);
        });
        app.MapPut("/empresas/{cnpj}", async (HttpContext context, string cnpj) =>
        {
            var body = await Body(context);
            lock (gate)
            {
                if (Empresas.ContainsKey(cnpj))
                {
                    Empresas[cnpj] = body;
                    body = null;
                }
            }
            await (body is null ? Json(context, 200, "{}") : Error(context, 404, "NotFound", "Empresa não encontrada"));
        });
        app.MapPost("/empresas", async context =>
        {
            var body = await Body(context);
            if (body["email"]?.ToString() is null or "" || body["endereco"] is null)
            {
                await Error(context, 400, "ValidationFailed", "email obrigatório");
                return;
            }
            lock (gate)
            {
                Empresas[body["cpf_cnpj"]!.ToString()] = body;
            }
            await Json(context, 200, "{}");
        });
        app.MapPut("/empresas/{cnpj}/nfe", async (HttpContext context, string cnpj) =>
        {
            var body = await Body(context);
            lock (gate)
            {
                Nfe[cnpj] = body;
            }
            await Json(context, 200, "{}");
        });
        app.MapPut("/empresas/{cnpj}/nfce", async (HttpContext context, string cnpj) =>
        {
            var body = await Body(context);
            lock (gate)
            {
                Nfce[cnpj] = body;
            }
            await Json(context, 200, "{}");
        });
        app.MapPut("/empresas/{cnpj}/nfse", async (HttpContext context, string cnpj) =>
        {
            var body = await Body(context);
            lock (gate)
            {
                Nfse[cnpj] = body;
            }
            await Json(context, 200, "{}");
        });
        app.MapPut("/empresas/{cnpj}/certificado", async (HttpContext context, string cnpj) =>
        {
            var body = await Body(context);
            bool known;
            lock (gate)
            {
                known = Empresas.ContainsKey(cnpj);
            }
            if (!known)
            {
                await Error(context, 404, "NotFound", "Empresa não encontrada");
                return;
            }
            byte[] pfx;
            try
            {
                pfx = Convert.FromBase64String(body["certificado"]?.ToString() ?? "");
            }
            catch (FormatException)
            {
                pfx = [];
            }
            if (pfx.Length == 0 || pfx[0] != 0x30)
            {
                await Error(context, 400, "InvalidCertificate", "Arquivo inválido");
                return;
            }
            var (holder, until) = (cnpj, DateTime.UtcNow.AddYears(1));
            switch (body["password"]?.ToString())
            {
                case "senha":
                    break;
                case "outro":
                    holder = "11222333000181";
                    break;
                case "vencido":
                    until = DateTime.UtcNow.AddDays(-2);
                    break;
                default:
                    await Error(context, 400, "InvalidCertificatePassword", "Senha do certificado inválida");
                    return;
            }
            lock (gate)
            {
                certificates.Add(cnpj);
            }
            string At(DateTime t) => t.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            await Json(context, 200, new JsonObject
            {
                ["id"] = "c1", ["serial_number"] = "5A3F", ["issuer_name"] = "AC SOLUTI Multipla v5",
                ["not_valid_before"] = At(DateTime.UtcNow.AddDays(-10)), ["not_valid_after"] = At(until), ["thumbprint"] = "AB12CD34",
                ["subject_name"] = "CN=LOJA A LTDA:" + holder, ["cpf_cnpj"] = holder, ["nome_razao_social"] = "LOJA A LTDA",
            }.ToJsonString());
        });
        app.MapDelete("/empresas/{cnpj}/certificado", async (HttpContext context, string cnpj) =>
        {
            bool removed;
            lock (gate)
            {
                removed = certificates.Remove(cnpj);
            }
            if (!removed)
            {
                await Error(context, 404, "NotFound", "Certificado não encontrado");
                return;
            }
            context.Response.StatusCode = 204;
        });
        app.MapGet("/nfse/cidades/{ibge}", (HttpContext context, string ibge) => ibge switch
        {
            "3550308" => Json(context, 200, """
                {"codigo_ibge": "3550308", "uf": "SP", "municipio": "São Paulo", "provedor": "padrao",
                "ambientes": ["homologacao", "producao"], "credenciais": []}
                """),
            "4106902" => Json(context, 200, """
                {"codigo_ibge": "4106902", "uf": "PR", "municipio": "Curitiba", "provedor": "ISSCuritiba",
                "ambientes": ["producao"], "credenciais": ["login", "senha"]}
                """),
            _ => Error(context, 404, "NotFound", "Município não atendido"),
        });

        // ---- the NFS-e
        app.MapPost("/nfse/dps", async context =>
        {
            var body = await Body(context);
            string? answer = null;
            lock (gate)
            {
                Sent.Add(body);
                var reference = body["referencia"]?.ToString() ?? "";
                if (notas.Values.FirstOrDefault(n => n.Reference == reference) is { } known)
                {
                    answer = NfseView(known);
                }
                else if (body["infDPS"]?["serv"]?["cServ"]?["cTribNac"]?.ToString() != "990101")
                {
                    var n = new Nota { Id = "nfse-" + (notas.Count + 1), Reference = reference, Status = "processando" };
                    notas[n.Id] = n;
                    answer = NfseView(n);
                }
            }
            await (answer is null ? Error(context, 400, "ValidationFailed", "Código de tributação nacional inexistente") : Json(context, 200, answer));
        });
        app.MapGet("/nfse/{id}", async (HttpContext context, string id) =>
        {
            string? answer = null;
            lock (gate)
            {
                if (notas.TryGetValue(id, out var n))
                {
                    if (n is { Status: "processando", Stuck: false })
                    {
                        n.Status = "autorizada";
                    }
                    answer = NfseView(n);
                }
            }
            await (answer is null ? Error(context, 404, "NotFound", "NFS-e não encontrada") : Json(context, 200, answer));
        });
        app.MapPost("/nfse/{id}/cancelamento", async (HttpContext context, string id) =>
        {
            var body = await Body(context);
            await Json(context, 200, (body["motivo"]?.ToString() ?? "").Contains("recusar", StringComparison.Ordinal)
                ? """{"id": "c1", "status": "rejeitado", "mensagens": [{"codigo": "E1", "descricao": "Prazo de cancelamento expirado"}]}"""
                : """{"id": "c1", "status": "pendente", "mensagens": []}""");
        });
        app.MapGet("/nfse/{id}/{what}", async (HttpContext context, string id, string what) =>
        {
            if (what != "cancelamento")
            {
                await File(context, what, "%PDF-1.4 danfse", "<NFSe/>");
                return;
            }
            lock (gate)
            {
                notas[id].Status = "cancelada";
            }
            await Json(context, 200, """{"id": "c1", "status": "concluido", "mensagens": []}""");
        });
        app.MapPost("/nfse/{id}/email", async (HttpContext context, string id) =>
        {
            lock (gate)
            {
                Emails++;
            }
            await Json(context, 200, """{"id": "e1", "status": "pending"}""");
        });

        // ---- the NF-e and the NFC-e
        foreach (var kind in new[] { "nfe", "nfce" })
        {
            NfeRoutes(kind, kind == "nfce" ? 65 : 55);
        }

        // ---- the events: pendente when sent, registrado when asked
        async Task Event(HttpContext context, string prefix, string field)
        {
            var body = await Body(context);
            string id;
            lock (gate)
            {
                Sent.Add(body);
                id = prefix + Sent.Count;
            }
            await Json(context, 200, (body[field]?.ToString() ?? "").Contains("recusar", StringComparison.Ordinal)
                ? $$"""{"id": "{{id}}", "status": "rejeitado", "codigo_status": 573, "motivo_status": "Rejeição: Duplicidade de evento"}"""
                : $$"""{"id": "{{id}}", "status": "pendente"}""");
        }
        Task Asked(HttpContext context, string id) => Json(context, 200, $$"""
            {"id": "{{id}}", "status": "registrado", "codigo_status": 135, "motivo_status": "Evento registrado e vinculado a NF-e",
            "numero_protocolo": "135260000000001"}
            """);
        app.MapPost("/nfe/{id}/carta-correcao", (HttpContext context, string id) => Event(context, "cce-", "correcao"));
        app.MapPost("/nfe/inutilizacoes", context => Event(context, "inut-", "justificativa"));
        app.MapGet("/nfe/eventos/{id}", Asked);
        app.MapPost("/nfce/inutilizacoes", context => Event(context, "inutc-", "justificativa"));
        app.MapGet("/nfe/inutilizacoes/{id}", Asked);
        app.MapGet("/nfce/inutilizacoes/{id}", Asked);
        app.MapGet("/nfe/eventos/{id}/{what}", (HttpContext context, string id, string what) => File(context, what, "%PDF-1.4 evento", "<procEventoNFe/>"));
        app.MapGet("/nfe/inutilizacoes/{id}/{what}", (HttpContext context, string id, string what) =>
            File(context, what, "%PDF-1.4 evento", "<procEventoNFe/>"));
        app.MapGet("/nfce/inutilizacoes/{id}/{what}", (HttpContext context, string id, string what) =>
            File(context, what, "%PDF-1.4 evento", "<procEventoNFe/>"));
        DistributionRoutes();
    }

    /// <summary>The routes of the NF-e (/nfe, model 55) or of the NFC-e (/nfce, model 65)</summary>
    private void NfeRoutes(string kind, int model)
    {
        app.MapPost("/" + kind, async context =>
        {
            var body = await Body(context);
            string answer;
            lock (gate)
            {
                Sent.Add(body);
                var reference = body["referencia"]?.ToString() ?? "";
                if (nfes.Values.FirstOrDefault(n => n.Reference == reference) is not { } n)
                {
                    var ide = body["infNFe"]?["ide"];
                    n = new Nota
                    {
                        Id = kind + "-" + (nfes.Count + 1), Reference = reference, Status = "pendente", Model = model,
                        Series = (int)(ide?["serie"]?.GetValue<decimal>() ?? 0), Number = (int)(ide?["nNF"]?.GetValue<decimal>() ?? 0),
                    };
                    if (body["infNFe"]?["Id"]?.ToString() is { } key && key.StartsWith("NFe", StringComparison.Ordinal))
                    {
                        n.Key = key[3..];
                    }
                    if (body["infNFe"]!["det"]!.AsArray().Any(item => item?["prod"]?["NCM"]?.ToString() == "99999999"))
                    {
                        n.Status = "rejeitado";
                    }
                    nfes[n.Id] = n;
                }
                answer = NfeView(n);
            }
            await Json(context, 200, answer);
        });
        app.MapGet("/" + kind + "/{id}", async (HttpContext context, string id) =>
        {
            string? answer = null;
            lock (gate)
            {
                if (nfes.TryGetValue(id, out var n))
                {
                    if (n.Status == "pendente")
                    {
                        n.Status = "autorizado";
                    }
                    answer = NfeView(n);
                }
            }
            await (answer is null ? Error(context, 404, "NotFound", "NF-e não encontrada") : Json(context, 200, answer));
        });
        app.MapPost("/" + kind + "/{id}/cancelamento", async (HttpContext context, string id) =>
        {
            var body = await Body(context);
            await Json(context, 200, (body["justificativa"]?.ToString() ?? "").Contains("recusar", StringComparison.Ordinal)
                ? """{"id": "e1", "status": "rejeitado", "codigo_status": 501, "motivo_status": "Rejeição: prazo de cancelamento superior ao previsto"}"""
                : """{"id": "e1", "status": "pendente"}""");
        });
        app.MapPost("/" + kind + "/{id}/email", (HttpContext context, string id) =>
        {
            lock (gate)
            {
                Emails++;
            }
            context.Response.StatusCode = 204;
            return Task.CompletedTask;
        });
        var xml = model == 65
            ? """<nfeProc versao="4.00"><NFe><infNFe/><infNFeSupl><qrCode><![CDATA[https://www.homologacao.nfce.fazenda.sp.gov.br/qrcode?p=35261112345678000195650010000000011000000017|3|2]]></qrCode><urlChave>https://www.homologacao.nfce.fazenda.sp.gov.br/consulta</urlChave></infNFeSupl></NFe></nfeProc>"""
            : "<nfeProc/>";
        app.MapGet("/" + kind + "/{id}/{what}", async (HttpContext context, string id, string what) =>
        {
            if (what != "cancelamento")
            {
                await File(context, what, "%PDF-1.4 danfe", xml);
                return;
            }
            lock (gate)
            {
                nfes[id].Status = "cancelado";
            }
            await Json(context, 200, """{"id": "e1", "status": "registrado", "codigo_status": 135, "motivo_status": "Evento registrado e vinculado a NF-e"}""");
        });
    }

    /// <summary>
    /// The distribution of the DF-e (11 §13): a request is processando at first; the SEFAZ gives
    /// the summary of a note until it is manifested, then the whole note
    /// </summary>
    private void DistributionRoutes()
    {
        app.MapGet("/distribuicao/nfe/documentos", context => Json(context, 200, """{"data": []}"""));
        app.MapPost("/distribuicao/nfe", async context =>
        {
            var body = await Body(context);
            var key = body["cons_chave"]?.ToString() ?? "";
            if (body["tipo_consulta"]?.ToString() != "cons-chave" || body["ambiente"]?.ToString() != "producao")
            {
                await Error(context, 400, "ValidationFailed", "consulta inválida");
                return;
            }
            string id;
            lock (gate)
            {
                id = "dist-" + (distributions.Count + 1);
                JsonArray documents = !DistXml.ContainsKey(key)
                    ? []
                    : manifested.Contains(key)
                        ? [new JsonObject { ["id"] = "doc-" + key, ["schema"] = "procNFe_v4.00.xsd", ["tipo_documento"] = "nota", ["chave_acesso"] = key, ["resumo"] = false }]
                        : [new JsonObject { ["id"] = "res-" + key, ["schema"] = "resNFe_v1.01.xsd", ["tipo_documento"] = "nota", ["chave_acesso"] = key, ["resumo"] = true }];
                distributions[id] = new JsonObject
                {
                    ["id"] = id, ["status"] = "concluido", ["codigo_status"] = documents.Count == 0 ? 137 : 138,
                    ["motivo_status"] = documents.Count == 0 ? "Nenhum documento localizado" : "Documento localizado", ["documentos"] = documents,
                }.ToJsonString();
            }
            await Json(context, 200, $$"""{"id": "{{id}}", "status": "processando", "codigo_status": null, "documentos": []}""");
        });
        app.MapGet("/distribuicao/nfe/{id}", (HttpContext context, string id) =>
        {
            lock (gate)
            {
                return Json(context, 200, distributions[id]);
            }
        });
        app.MapGet("/distribuicao/nfe/documentos/{id}/xml", (HttpContext context, string id) =>
        {
            string xml;
            lock (gate)
            {
                xml = DistXml[id.StartsWith("doc-", StringComparison.Ordinal) ? id[4..] : id];
            }
            context.Response.ContentType = "application/xml";
            return context.Response.WriteAsync(xml);
        });
        app.MapPost("/distribuicao/nfe/manifestacoes", async context =>
        {
            var body = await Body(context);
            if (body["tipo_evento"]?.ToString() != "210210")
            {
                await Error(context, 400, "ValidationFailed", "evento inválido");
                return;
            }
            lock (gate)
            {
                manifested.Add(body["chave_acesso"]!.ToString());
            }
            await Json(context, 200, """{"id": "man-1", "status": "pendente"}""");
        });
    }

    public static async Task<FakeAcbr> Start()
    {
        var fake = new FakeAcbr();
        await fake.app.StartAsync();
        fake.Url = fake.app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return fake;
    }

    /// <summary>The API of the tests with this ACBr API; the token of a test is its own (acbr_token is global)</summary>
    public async Task<TestApi> Api(ApiFixture fixture)
    {
        await fixture.Api.Exec("delete from acbr_token");
        return await fixture.Start("ACBR_CLIENT_ID", Client, "ACBR_CLIENT_SECRET", Secret, "ACBR_BASE_URL", Url, "ACBR_AUTH_URL", Url + "/token");
    }

    public async ValueTask DisposeAsync() => await app.DisposeAsync();
}
