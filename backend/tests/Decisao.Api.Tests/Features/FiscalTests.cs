using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Api.Common.Settings;
using Decisao.Api.Features.Fiscal;
using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Decisao.Api.Tests.Features;

/// <summary>
/// The fiscal emission through the ACBr API (docs/11): the settings and the certificate, the NFS-e
/// of a service order, the NF-e of a sale and of the parts of an order, its events, the NFS-e of
/// the subscriptions and the notas a month of the plan
/// </summary>
[Collection("api")]
public sealed class FiscalTests(ApiFixture fixture)
{
    /// <summary>A stand-in for an A1: the fake reads only its first byte (a DER SEQUENCE)</summary>
    private static readonly byte[] Pfx = [0x30, 0x82, 0x0a, 0x01, 0x02, 0x03];

    private static void Same(string json, JsonNode? node) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(json), node), $"expected {json}, got {node?.ToJsonString() ?? "null"}");

    private static int Count(JsonNode? list) => list!.AsArray().Count;

    private static Task<Reply> Certificate(TestApi api, string path, Session session, string password, byte[]? data = null) =>
        api.Put(path, Uploads.Form(data ?? Pfx, "a1.pfx", "application/x-pkcs12", "password", password), session);

    private static Task<Reply> Certificate(TestApi api, Session o, string password, byte[]? data = null) =>
        Certificate(api, "/v1/fiscal/certificate", o, password, data);

    /// <summary>The registration the ACBr API requires</summary>
    private static async Task Company(TestApi api, Session o, string city = "São Paulo", string ibge = "3550308", string state = "SP") =>
        (await api.Put("/v1/companies/current", new
        {
            legalName = "Loja A Ltda", tradeName = "Loja A", taxRegime = "simples_nacional", stateRegistration = "110042490114",
            municipalRegistration = "12345", email = "fiscal@loja.com.br", phone = "(11) 99999-0000", zipCode = "01001000",
            street = "Praça da Sé", number = "1", district = "Sé", city, cityIbgeCode = ibge, state,
        }, o)).Expect(200);

    /// <summary>A company ready for the NFS-e: the registration, the certificate and the settings of the service</summary>
    private static async Task NfseCompany(TestApi api, Session o)
    {
        await Company(api, o);
        (await Certificate(api, o, "senha")).Expect(200);
        (await api.Put("/v1/fiscal/settings", new { nfse = new { enabled = true, nationalCode = "14.01.01", issRate = "2" } }, o)).Expect(200);
    }

    /// <summary>A company ready for the NF-e: the registration, the certificate, the NF-e on</summary>
    private static async Task NfeCompany(TestApi api, Session o)
    {
        await Company(api, o);
        (await Certificate(api, o, "senha")).Expect(200);
        (await api.Put("/v1/fiscal/settings", new { nfe = new { enabled = true, additionalInfo = "Troca em 7 dias" } }, o)).Expect(200);
    }

    private static async Task<int> Poll(TestApi api, TimeSpan after)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await FiscalJobs.Poll(scope.ServiceProvider, DateTime.UtcNow + after);
    }

    private static async Task<string> Unit(TestApi api, Session o, string code) => (await api.Get("/v1/units?code=" + code, o)).Expect(200)[0].S("id");

    private static async Task<string> Store(TestApi api, Session o) => (await api.Get("/v1/stores", o)).Expect(200)[0].S("id");

    private static async Task<string> Method(TestApi api, Session o, string kind) =>
        (await api.Get("/v1/payment-methods?kind=" + kind, o)).Expect(200)[0].S("id");

    private static async Task OpenCash(TestApi api, Session o) => (await api.Post("/v1/cash-sessions/open", new
    {
        storeId = await Store(api, o),
        financialAccountId = (await api.Get("/v1/payment-methods?kind=cash", o)).Expect(200)[0].S("financialAccountId"), openingAmount = "0",
    }, o)).Expect(201);

    private static async Task Stock(TestApi api, Session o, string product, string quantity, string cost)
    {
        var warehouse = (await api.Get("/v1/warehouses?isDefault=true", o)).Expect(200)[0].S("id");
        (await api.Post("/v1/stock/adjustments", new
        {
            warehouseId = warehouse, reason = "initial", items = new[] { new { productId = product, quantity, unitCost = cost } },
        }, o)).Expect(201);
    }

    /// <summary>A part with 5 in stock at cost 20, sold for 50</summary>
    private static async Task<string> Part(TestApi api, Session o)
    {
        var id = await api.Create(o, "/v1/products", new { sku = "TELA", name = "Tela", unitId = await Unit(api, o, "UN"), salePrice = "50" });
        await Stock(api, o, id, "5", "20");
        return id;
    }

    private static async Task<string> Labor(TestApi api, Session o) => await api.Create(o, "/v1/products", new
    {
        sku = "MAO", name = "Mão de obra", kind = "service", unitId = await Unit(api, o, "HR"), salePrice = "80",
    });

    /// <summary>A product with 10 in stock and its NCM</summary>
    private static async Task<string> FiscalProduct(TestApi api, Session o, string sku, string price, string? ncm)
    {
        var id = await api.Create(o, "/v1/products", new
        {
            sku, name = "Produto " + sku, unitId = await Unit(api, o, "UN"), salePrice = price, ncm, cstCsosn = ncm is null ? null : "102",
            barcode = sku == "CABO" ? "7891000315507" : null,
        });
        await Stock(api, o, id, "10", "4");
        return id;
    }

    /// <summary>A customer with CPF and address, in São Paulo or in Rio de Janeiro (another state)</summary>
    private static Task<string> Buyer(TestApi api, Session o, string state) => api.Create(o, "/v1/partners", new
    {
        personType = "individual", name = "Ana Lima", document = "52998224725", email = "ana@cliente.com.br",
        addresses = new[]
        {
            new
            {
                street = "Rua do Ouvidor", number = "50", district = "Centro", city = state == "RJ" ? "Rio de Janeiro" : "São Paulo",
                cityIbgeCode = state == "RJ" ? "3304557" : "3550308", state, zipCode = "20040030",
            },
        },
    });

    private static Task<string> Carlos(TestApi api, Session o, bool contact = true) => api.Create(o, "/v1/partners", new
    {
        personType = "individual", name = "Carlos Souza", document = "52998224725", email = contact ? "carlos@cliente.com.br" : null,
        phone = contact ? "11988887777" : null,
        addresses = new[]
        {
            new
            {
                street = "Rua Augusta", number = "500", district = "Consolação", city = "São Paulo", cityIbgeCode = "3550308", state = "SP",
                zipCode = "01304000",
            },
        },
    });

    private static async Task<JsonObject> Order(TestApi api, Session o, string customer, params object[] items) => new()
    {
        ["customerId"] = customer, ["storeId"] = await Store(api, o), ["reportedIssue"] = "Não liga",
        ["equipments"] = new JsonArray(new JsonObject
        {
            ["equipmentType"] = "Celular", ["model"] = "X10", ["serialNumber"] = "SN-123", ["passwordHint"] = "1234",
        }),
        ["items"] = JsonSerializer.SerializeToNode(items),
    };

    private static async Task<JsonNode> Complete(TestApi api, Session o, string id, string solution)
    {
        (await api.Post($"/v1/service-orders/{id}/status", new { status = "in_progress" }, o)).Expect(200);
        return (await api.Post($"/v1/service-orders/{id}/complete", new { solution }, o)).Expect(200);
    }

    /// <summary>An order of a customer with CPF and address: a part (50) and 1.5 h of labor (120), 17 of discount, completed</summary>
    private static async Task<(string Id, string Code)> CompletedOrder(TestApi api, Session o)
    {
        var body = await Order(api, o, await Carlos(api, o),
            new { productId = await Part(api, o), quantity = "1" }, new { productId = await Labor(api, o), quantity = "1.5" });
        body["discountAmount"] = "17";
        var id = await api.Create(o, "/v1/service-orders", body);
        return (id, (await Complete(api, o, id, "Troca da tela")).S("code"));
    }

    private static async Task<JsonObject> Sale(TestApi api, Session o, string? customer, bool complete, string product, string amount = "10.00") => new()
    {
        ["storeId"] = await Store(api, o), ["customerId"] = customer, ["complete"] = complete,
        ["items"] = new JsonArray(new JsonObject { ["productId"] = product, ["quantity"] = "1" }),
        ["payments"] = new JsonArray(new JsonObject { ["paymentMethodId"] = await Method(api, o, "pix"), ["amount"] = amount }),
    };

    private static async Task<Reply> IssueSale(TestApi api, Session o, JsonObject sale) =>
        await api.Post("/v1/sales-orders/" + await api.Create(o, "/v1/sales-orders", sale) + "/nfe", new { }, o);

    [Fact]
    public async Task TheFiscalSettingsGoToTheAcbrApi()
    {
        await using var acbr = await FakeAcbr.Start();
        await using var api = await acbr.Api(fixture);
        var o = await api.SignUp("Loja A");
        var cnpj = o.CompanyId;
        // The defaults, and what is missing: nothing was sent yet
        var settings = (await api.Get("/v1/fiscal/settings", o)).Expect(200);
        Assert.Equal("true", settings.S("available"));
        Assert.Equal("homologacao", settings.S("nfe.environment"));
        Assert.Equal("1", settings.S("nfe.nextNumberHomologacao"));
        Assert.Equal("1", settings.S("nfe.crt"));
        Assert.Null(settings["certificate"]);
        Assert.Null(settings["syncedAt"]);
        Same("""["email","address","certificate"]""", settings["missing"]);
        // Without the e-mail and the address the settings are kept and not sent
        var kept = (await api.Put("/v1/fiscal/settings", new { nfse = new { enabled = true, nationalCode = "01.07.01", issRate = "2.5" } }, o))
            .Expect(200);
        Assert.Equal("010701", kept.S("nfse.nationalCode"));
        Assert.Equal("2.50", kept.S("nfse.issRate"));
        Assert.Null(kept["syncedAt"]);
        Assert.False(acbr.Empresas.ContainsKey(cnpj));
        // The certificate needs the company at the ACBr API
        (await Certificate(api, o, "senha")).Problem(422, "fiscal_company_incomplete");
        // With the registration: the empresa, the NF-e (CRT 1) and the NFS-e of São Paulo (Simples: opSimpNac 3)
        await Company(api, o);
        var synced = (await api.Put("/v1/fiscal/settings", new { nfe = new { enabled = true, series = 2, cfopInternal = "5405" } }, o)).Expect(200);
        Assert.NotNull(synced["syncedAt"]);
        Assert.Equal("padrao", synced.S("nfse.provider"));
        Assert.Equal("5405", synced.S("nfe.cfopInternal"));
        Assert.Equal("2", synced.S("nfe.series"));
        Same("""["certificate"]""", synced["missing"]);
        var empresa = acbr.Empresas[cnpj];
        Assert.Equal("12345", empresa.S("inscricao_municipal"));
        Assert.Equal("11999990000", empresa.S("fone"));
        Assert.Equal("3550308", empresa.S("endereco.codigo_municipio"));
        Same("""{"CRT":1,"ambiente":"homologacao"}""", acbr.Nfe[cnpj]);
        Same("""{"opSimpNac":3,"regApTribSN":1,"regEspTrib":0}""", acbr.Nfse[cnpj]["regTrib"]);
        // A change of the company is sent again with the next fiscal write
        Assert.Equal("12345", (await api.Get("/v1/companies/current", o)).Expect(200).S("municipalRegistration"));
        await Company(api, o);
        Assert.Null((await api.Get("/v1/fiscal/settings", o)).Expect(200)["syncedAt"]);
        // Production is confirmed
        (await api.Put("/v1/fiscal/settings", new { nfe = new { environment = "producao" } }, o)).Invalid("confirmProduction");
        var production = (await api.Put("/v1/fiscal/settings", new { nfe = new { environment = "producao" }, confirmProduction = true }, o))
            .Expect(200);
        Assert.Equal("producao", production.S("nfe.environment"));
        Assert.Equal("producao", acbr.Nfe[cnpj].S("ambiente"));
        foreach (var (field, body) in new (string, object)[]
        {
            ("nfe.environment", new { nfe = new { environment = "teste" } }),
            ("nfe.cfopInternal", new { nfe = new { cfopInternal = "6102" } }),
            ("nfe.series", new { nfe = new { series = 900 } }),
            ("nfse.nationalCode", new { nfse = new { nationalCode = "123" } }),
            ("nfse.issRate", new { nfse = new { issRate = 7 } }),
        })
        {
            (await api.Put("/v1/fiscal/settings", body, o)).Invalid(field);
        }
        // One token for all of it: the endpoint takes 4 an hour
        Assert.Equal(1, acbr.Tokens);
    }

    [Fact]
    public async Task TheCertificateIsSentToTheAcbrApiAndOnlyItsDataKept()
    {
        await using var acbr = await FakeAcbr.Start();
        await using var api = await acbr.Api(fixture);
        var o = await api.SignUp("Loja A");
        var cnpj = o.CompanyId;
        await Company(api, o);
        (await Certificate(api, o, "")).Invalid("password");
        (await Certificate(api, o, "senha", "texto"u8.ToArray())).Invalid("file");
        (await Certificate(api, o, "errada")).Problem(422, "certificate_invalid");
        // Of another CNPJ, or expired: refused and taken out of the ACBr API
        (await Certificate(api, o, "outro")).Invalid("file");
        Assert.False(acbr.HasCertificate(cnpj));
        (await Certificate(api, o, "vencido")).Invalid("file");
        Assert.Null((await api.Get("/v1/fiscal/settings", o)).Expect(200)["certificate"]);
        // The certificate of the company
        var sent = (await Certificate(api, o, "senha")).Expect(200);
        Assert.Equal(cnpj, sent.S("certificate.cnpj"));
        Assert.Equal("AC SOLUTI Multipla v5", sent.S("certificate.issuer"));
        Assert.Equal("false", sent.S("certificate.expired"));
        Assert.True(int.Parse(sent.S("certificate.daysLeft"), CultureInfo.InvariantCulture) >= 364);
        Same("[]", sent["missing"]);
        // The password is not kept anywhere
        Assert.Equal(1, await api.Scalar<long>(
            "select count(*) from fiscal_settings where tenant_id = $1 and certificate_thumbprint = 'AB12CD34'", cnpj));
        Assert.DoesNotContain("senha", (await api.Get("/v1/fiscal/settings", o)).Text);
        // A member without fiscal.manage reads (manager) or does not see (seller) it
        var manager = await api.Member(o, "manager");
        Assert.Equal(cnpj, (await api.Get("/v1/fiscal/settings", manager)).Expect(200).S("certificate.cnpj"));
        (await Certificate(api, manager, "senha")).Problem(403, "forbidden");
        (await api.Get("/v1/fiscal/settings", await api.Member(o, "seller"))).Problem(403, "forbidden");
        // Removed
        (await api.Delete("/v1/fiscal/certificate", manager)).Problem(403, "forbidden");
        (await api.Delete("/v1/fiscal/certificate", o)).Expect(204);
        Assert.False(acbr.HasCertificate(cnpj));
        Same("""["certificate"]""", (await api.Get("/v1/fiscal/settings", o)).Expect(200)["missing"]);
    }

    [Fact]
    public async Task ThePrefectureCredentialsAreSealedAndSentWithTheNfseConfiguration()
    {
        await using var acbr = await FakeAcbr.Start();
        await using var api = await acbr.Api(fixture);
        var o = await api.SignUp("Loja A");
        var cnpj = o.CompanyId;
        await Company(api, o, "Curitiba", "4106902", "PR");
        // Curitiba asks a login of the prefecture
        var city = (await api.Get("/v1/fiscal/cities/4106902", o)).Expect(200);
        Assert.Equal("ISSCuritiba", city.S("provider"));
        Same("""["login","senha"]""", city["credentials"]);
        (await api.Get("/v1/fiscal/cities/9999999", o)).Problem(404, "not_found");
        (await api.Get("/v1/fiscal/cities/123", o)).Invalid("ibge");
        var settings = (await api.Put("/v1/fiscal/settings", new { nfse = new { enabled = true, nationalCode = "140101" } }, o)).Expect(200);
        Same("""["login","senha"]""", settings["nfse"]!["cityCredentials"]);
        Same("""["prefectureCredentials","certificate"]""", settings["missing"]);
        var saved = (await api.Put("/v1/fiscal/prefecture-credentials", new { login = "loja", password = "s3cr3t" }, o)).Expect(200);
        Assert.Equal("true", saved.S("nfse.prefectureCredentialsSet"));
        Assert.DoesNotContain("s3cr3t", (await api.Get("/v1/fiscal/settings", o)).Text);
        Same("""{"login":"loja","senha":"s3cr3t"}""", acbr.Nfse[cnpj]["prefeitura"]);
        var sealedText = await api.Scalar<string>("select nfse_prefecture_sealed from fiscal_settings where tenant_id = $1", cnpj);
        Assert.DoesNotContain("s3cr3t", sealedText);
        Assert.DoesNotContain("loja", sealedText);
        // Curitiba has no homologação (docs/11 §10): known after the first sync, it is refused
        Same("""["producao"]""", settings["nfse"]!["cityEnvironments"]);
        (await api.Put("/v1/fiscal/settings", new { nfse = new { municipalCode = "0101" } }, o)).Invalid("nfse.environment");
        // A later change of the NFS-e sends them again (the configuration is replaced whole)
        (await api.Put("/v1/fiscal/settings", new { nfse = new { environment = "producao" }, confirmProduction = true }, o)).Expect(200);
        Same("""{"login":"loja","senha":"s3cr3t"}""", acbr.Nfse[cnpj]["prefeitura"]);
        Assert.Equal("producao", acbr.Nfse[cnpj].S("ambiente"));
        // All blank removes them
        var cleared = (await api.Put("/v1/fiscal/prefecture-credentials", new { }, o)).Expect(200);
        Assert.Equal("false", cleared.S("nfse.prefectureCredentialsSet"));
        Assert.Null(acbr.Nfse[cnpj]["prefeitura"]);
    }

    [Fact]
    public async Task ARevokedAcbrTokenIsAskedAgain()
    {
        await using var acbr = await FakeAcbr.Start();
        await using var api = await acbr.Api(fixture);
        var o = await api.SignUp("Loja A");
        await Company(api, o);
        (await api.Put("/v1/fiscal/settings", new { }, o)).Expect(200);
        Assert.Equal(1, acbr.Tokens);
        acbr.Revoked = "tok-1";
        (await api.Put("/v1/fiscal/settings", new { }, o)).Expect(200);
        Assert.Equal(2, acbr.Tokens);
        // The token is shared: sealed in acbr_token, not in clear
        Assert.Equal(1, await api.Scalar<long>("select count(*) from acbr_token where access_token not like 'tok-%'"));
    }

    [Fact]
    public async Task WithoutTheAcbrAccountTheEmissionIsOff()
    {
        var api = fixture.Api;
        var o = await api.SignUp("Loja A");
        Assert.Equal("false", (await api.Get("/v1/fiscal/settings", o)).Expect(200).S("available"));
        (await api.Put("/v1/fiscal/settings", new { }, o)).Problem(503, "fiscal_unavailable");
        (await Certificate(api, o, "senha")).Problem(503, "fiscal_unavailable");
        (await api.Delete("/v1/fiscal/certificate", o)).Problem(503, "fiscal_unavailable");
        (await api.Put("/v1/fiscal/prefecture-credentials", new { login = "x" }, o)).Problem(503, "fiscal_unavailable");
        (await api.Get("/v1/fiscal/cities/3550308", o)).Problem(503, "fiscal_unavailable");
    }

    [Fact]
    public async Task TheOwnersAreWarnedBeforeTheCertificateExpires()
    {
        await using var acbr = await FakeAcbr.Start();
        await using var api = await acbr.Api(fixture);
        var o = await api.SignUp("Loja A");
        await Company(api, o);
        (await Certificate(api, o, "senha")).Expect(200);
        var until = await api.Scalar<DateTime>("select certificate_valid_until from fiscal_settings where tenant_id = $1", o.CompanyId);
        async Task Run(DateTime at)
        {
            await using var scope = api.Services.CreateAsyncScope();
            await FiscalJobs.Certificates(scope.ServiceProvider.GetRequiredService<AppDbContext>(),
                scope.ServiceProvider.GetRequiredService<AppSettings>(), at.ToUniversalTime());
        }
        await Run(until.AddDays(-40));
        Assert.Equal(0, await api.Mails(o.Email, "certificate_expiring"));
        await Run(until.AddDays(-29));
        await Run(until.AddDays(-28));
        Assert.Equal(1, await api.Mails(o.Email, "certificate_expiring"));
        // The job did not run at 7 days: the one at 1 day stands for it
        await Run(until.AddHours(-12));
        Assert.Equal(2, await api.Mails(o.Email, "certificate_expiring"));
        await Run(until.AddHours(1));
        await Run(until.AddHours(48));
        Assert.Equal(1, await api.Mails(o.Email, "certificate_expired"));
        Assert.Equal(2, await api.Mails(o.Email, "certificate_expiring"));
        // A new certificate starts the warnings again
        (await Certificate(api, o, "senha")).Expect(200);
        Same("[]", (await api.Get("/v1/fiscal/settings", o)).Expect(200)["missing"]);
    }

    [Fact]
    public async Task AnNfseIsIssuedFromACompletedServiceOrder()
    {
        await using var acbr = await FakeAcbr.Start();
        await using var api = await acbr.Api(fixture);
        var o = await api.SignUp("Loja A");
        var (id, code) = await CompletedOrder(api, o);
        var issue = $"/v1/service-orders/{id}/nfse";
        // Not ready: the NFS-e is off
        (await api.Post(issue, new { }, o)).Problem(422, "fiscal_not_ready");
        await NfseCompany(api, o);
        var doc = (await api.Post(issue, new { }, o)).Expect(202);
        Assert.Equal("pending", doc.S("status"));
        Assert.Equal("nfse", doc.S("kind"));
        Assert.Equal(code, doc.S("sourceCode"));
        Assert.Equal("Carlos Souza", doc.S("customerName"));
        // 120 of services less their share of the discount: 17 × 120/170 = 12
        Assert.Equal("108.00", doc.S("amount"));
        var docId = doc.S("id");
        // The DPS: the referencia, the services, the tomador with CPF and address
        var dps = acbr.Last;
        Assert.Equal(docId, dps.S("referencia"));
        Assert.Equal("homologacao", dps.S("ambiente"));
        Assert.Equal("padrao", dps.S("provedor"));
        Same("120", Json.At(dps, "infDPS.valores.vServPrest.vServ"));
        Same("12", Json.At(dps, "infDPS.valores.vDescCondIncond.vDescIncond"));
        Same("""{"pAliq": 2, "tpRetISSQN": 1, "tribISSQN": 1}""", Json.At(dps, "infDPS.valores.trib.tribMun"));
        Assert.Equal("140101", dps.S("infDPS.serv.cServ.cTribNac"));
        var description = dps.S("infDPS.serv.cServ.xDescServ");
        Assert.Contains("1.5 x Mão de obra", description);
        Assert.Contains("Celular X10, série SN-123", description);
        Assert.DoesNotContain("Tela", description);
        Assert.Equal(o.CompanyId, dps.S("infDPS.prest.CNPJ"));
        Assert.Equal("52998224725", dps.S("infDPS.toma.CPF"));
        Assert.Equal("3550308", dps.S("infDPS.toma.end.endNac.cMun"));
        Assert.Equal("500", dps.S("infDPS.toma.end.nro"));
        // One live NFS-e per order
        (await api.Post(issue, new { }, o)).Problem(409, "fiscal_document_exists");
        // The job follows it: authorized, its XML in the storage
        await Poll(api, TimeSpan.FromMinutes(1));
        var authorized = (await api.Get("/v1/fiscal-documents/" + docId, o)).Expect(200);
        Assert.Equal("authorized", authorized.S("status"));
        Assert.Equal("101", authorized.S("number"));
        Assert.Equal("ABC123", authorized.S("verificationCode"));
        Assert.NotNull(authorized["authorizedAt"]);
        Assert.NotNull(await api.Scalar<string>("select xml_path from fiscal_document where id = $1", Guid.Parse(docId)));
        // The list of the order, the files, the e-mail
        Assert.Equal(1, Count((await api.Get("/v1/fiscal-documents?sourceId=" + id, o)).Expect(200)));
        Assert.Equal("nfse-101.pdf", (await api.Get($"/v1/fiscal-documents/{docId}/pdf", o)).Expect(200).S("fileName"));
        Assert.NotNull(await api.Scalar<string>("select pdf_path from fiscal_document where id = $1", Guid.Parse(docId)));
        (await api.Post($"/v1/fiscal-documents/{docId}/email", new { emails = new[] { "x" } }, o)).Invalid("emails[0]");
        (await api.Post($"/v1/fiscal-documents/{docId}/email", new { }, o)).Expect(204);
        Assert.Equal(1, acbr.Emails);
        // The cancellation: the reason, a refusal of the prefecture, then cancelled by the job
        var cancel = $"/v1/fiscal-documents/{docId}/cancel";
        (await api.Post(cancel, new { reason = "erro" }, o)).Invalid("reason");
        (await api.Post(cancel, new { reason = "Pode recusar este pedido" }, o)).Problem(422, "fiscal_rejected");
        Assert.Equal("authorized", (await api.Get("/v1/fiscal-documents/" + docId, o)).Expect(200).S("status"));
        Assert.Equal("cancelling", (await api.Post(cancel, new { reason = "Serviço lançado em duplicidade" }, o)).Expect(200).S("status"));
        var refreshed = (await api.Post($"/v1/fiscal-documents/{docId}/refresh", new { }, o)).Expect(200);
        Assert.Equal("cancelled", refreshed.S("status"));
        Assert.Equal("Serviço lançado em duplicidade", refreshed.S("cancelReason"));
        // Cancelled, the order has its NFS-e issued again
        Assert.Equal("pending", (await api.Post(issue, new { }, o)).Expect(202).S("status"));
    }

    [Fact]
    public async Task ARefusedNfseIsAnErrorAndIssuedAgain()
    {
        await using var acbr = await FakeAcbr.Start();
        await using var api = await acbr.Api(fixture);
        var o = await api.SignUp("Loja A");
        await NfseCompany(api, o);
        var (id, _) = await CompletedOrder(api, o);
        var simple = await api.Create(o, "/v1/partners", new { personType = "individual", name = "Carlos", phone = "11999990000" });
        var open = await api.Create(o, "/v1/service-orders", await Order(api, o, simple));
        (await api.Post($"/v1/service-orders/{open}/nfse", new { }, o)).Problem(409, "invalid_status");
        // Refused by the ACBr API: an error with its message, and nothing live
        (await api.Put("/v1/fiscal/settings", new { nfse = new { nationalCode = "99.01.01" } }, o)).Expect(200);
        var refused = (await api.Post($"/v1/service-orders/{id}/nfse", new { }, o)).Expect(202);
        Assert.Equal("error", refused.S("status"));
        Assert.Equal("Código de tributação nacional inexistente", refused.S("messages.0.description"));
        (await api.Put("/v1/fiscal/settings", new { nfse = new { nationalCode = "140101" } }, o)).Expect(200);
        var again = (await api.Post($"/v1/service-orders/{id}/nfse", new { }, o)).Expect(202);
        Assert.Equal("pending", again.S("status"));
        // Without an answer in 24 h, an error
        acbr.Stick(true);
        await Poll(api, TimeSpan.FromHours(1));
        Assert.Equal("pending", (await api.Get("/v1/fiscal-documents/" + again.S("id"), o)).Expect(200).S("status"));
        await Poll(api, TimeSpan.FromHours(25));
        var late = (await api.Get("/v1/fiscal-documents/" + again.S("id"), o)).Expect(200);
        Assert.Equal("error", late.S("status"));
        Assert.Equal("timeout", late.S("messages.0.code"));
        // The list by status
        Assert.Equal(2, Count((await api.Get("/v1/fiscal-documents?status=error", o)).Expect(200)));
        (await api.Get("/v1/fiscal-documents?status=nope", o)).Invalid("status");
    }

    [Fact]
    public async Task AnNfeIsIssuedFromACompletedSale()
    {
        await using var acbr = await FakeAcbr.Start();
        await using var api = await acbr.Api(fixture);
        var o = await api.SignUp("Loja A");
        await OpenCash(api, o);
        var product = await FiscalProduct(api, o, "CABO", "19.90", "85444200");
        // A product (2 × 19.90) and a service (30), 10 of freight, paid with pix (60) and cash (19.80, 30 given)
        var service = await api.Create(o, "/v1/products", new
        {
            sku = "INST", name = "Instalação", kind = "service", unitId = await Unit(api, o, "HR"), salePrice = "30",
        });
        var sale = await api.Create(o, "/v1/sales-orders", new JsonObject
        {
            ["storeId"] = await Store(api, o), ["customerId"] = await Buyer(api, o, "RJ"), ["freightAmount"] = "10", ["complete"] = true,
            ["items"] = new JsonArray(new JsonObject { ["productId"] = product, ["quantity"] = "2" },
                new JsonObject { ["productId"] = service, ["quantity"] = "1" }),
            ["payments"] = new JsonArray(new JsonObject { ["paymentMethodId"] = await Method(api, o, "pix"), ["amount"] = "60.00" },
                new JsonObject { ["paymentMethodId"] = await Method(api, o, "cash"), ["amount"] = "19.80", ["receivedAmount"] = "30" }),
        });
        var issue = $"/v1/sales-orders/{sale}/nfe";
        (await api.Post(issue, new { }, o)).Problem(422, "fiscal_not_ready");
        await NfeCompany(api, o);
        var doc = (await api.Post(issue, new { }, o)).Expect(202);
        Assert.Equal("nfe", doc.S("kind"));
        Assert.Equal("pending", doc.S("status"));
        Assert.Equal("1", doc.S("series"));
        Assert.Equal("1", doc.S("number"));
        // The products and the freight: 39.80 + 10
        Assert.Equal("49.80", doc.S("amount"));
        var docId = doc.S("id");
        var body = acbr.Last;
        Assert.Equal(docId, body.S("referencia"));
        Assert.Equal("35", body.S("infNFe.ide.cUF"));
        Assert.Equal("1", body.S("infNFe.ide.nNF"));
        Assert.Equal("2", body.S("infNFe.ide.idDest"));
        Assert.Equal("1", body.S("infNFe.ide.indFinal"));
        Assert.Equal("1", body.S("infNFe.emit.CRT"));
        Assert.Equal("52998224725", body.S("infNFe.dest.CPF"));
        Assert.Equal("NF-E EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL", body.S("infNFe.dest.xNome"));
        Assert.Equal("9", body.S("infNFe.dest.indIEDest"));
        Assert.Equal("RJ", body.S("infNFe.dest.enderDest.UF"));
        // The service is left out; the CFOP follows the other state
        Assert.Equal(1, Count(Json.At(body, "infNFe.det")));
        Assert.Equal("6102", body.S("infNFe.det.0.prod.CFOP"));
        Assert.Equal("85444200", body.S("infNFe.det.0.prod.NCM"));
        Assert.Equal("7891000315507", body.S("infNFe.det.0.prod.cEAN"));
        Same("10", Json.At(body, "infNFe.det.0.prod.vFrete"));
        Same("""{"ICMSSN102": {"CSOSN": "102", "orig": 0}}""", Json.At(body, "infNFe.det.0.imposto.ICMS"));
        Same("49.8", Json.At(body, "infNFe.total.ICMSTot.vNF"));
        Same("0", Json.At(body, "infNFe.transp.modFrete"));
        // The payments of a sale with a service go in proportion: 60 and 19.80 of 79.80 on 49.80
        Same("""
            [{"indPag": 0, "tPag": "17", "vPag": 37.44, "card": {"tpIntegra": 2}}, {"indPag": 0, "tPag": "01", "vPag": 12.36}]
            """, Json.At(body, "infNFe.pag.detPag"));
        Assert.Contains("SIMPLES NACIONAL", body.S("infNFe.infAdic.infCpl"));
        Assert.Contains("Troca em 7 dias", body.S("infNFe.infAdic.infCpl"));
        (await api.Post(issue, new { }, o)).Problem(409, "fiscal_document_exists");
        // The job: authorized with its key, the XML kept
        await Poll(api, TimeSpan.FromMinutes(1));
        var authorized = (await api.Get("/v1/fiscal-documents/" + docId, o)).Expect(200);
        Assert.Equal("authorized", authorized.S("status"));
        Assert.Equal("35261112345678000195550010000000011000000017", authorized.S("accessKey"));
        Assert.Equal("Autorizado o uso da NF-e", authorized.S("messages.0.description"));
        Assert.NotNull(await api.Scalar<string>("select xml_path from fiscal_document where id = $1", Guid.Parse(docId)));
        Assert.Equal("nfe-1.pdf", (await api.Get($"/v1/fiscal-documents/{docId}/pdf", o)).Expect(200).S("fileName"));
        // The cancellation: refused by the SEFAZ, then registered
        var cancel = $"/v1/fiscal-documents/{docId}/cancel";
        (await api.Post(cancel, new { reason = "Pode recusar este pedido" }, o)).Problem(422, "fiscal_rejected");
        Assert.Equal("cancelling", (await api.Post(cancel, new { reason = "Venda lançada em duplicidade" }, o)).Expect(200).S("status"));
        Assert.Equal("cancelled", (await api.Post($"/v1/fiscal-documents/{docId}/refresh", new { }, o)).Expect(200).S("status"));
        // The next NF-e takes the next number
        Assert.Equal("2", (await api.Post(issue, new { }, o)).Expect(202).S("number"));
    }

    /// <summary>A tracked product with its NCM and the lots of its stock</summary>
    private static async Task<string> TrackedFiscal(TestApi api, Session o, string sku, string tracking, JsonArray lots)
    {
        var id = await api.Create(o, "/v1/products", new
        {
            sku, name = "Produto " + sku, unitId = await Unit(api, o, "UN"), salePrice = "10", ncm = "30049099", cstCsosn = "102", tracking,
        });
        var quantity = lots.Sum(l => int.Parse((string)l!["quantity"]!, System.Globalization.CultureInfo.InvariantCulture));
        var warehouse = (await api.Get("/v1/warehouses?isDefault=true", o)).Expect(200)[0].S("id");
        (await api.Post("/v1/stock/adjustments", new JsonObject
        {
            ["warehouseId"] = warehouse, ["reason"] = "initial",
            ["items"] = new JsonArray(new JsonObject
            {
                ["productId"] = id, ["quantity"] = quantity.ToString(System.Globalization.CultureInfo.InvariantCulture), ["unitCost"] = "4",
                ["lots"] = lots,
            }),
        }, o)).Expect(201);
        return id;
    }

    private static JsonObject LotOf(string code, string quantity, string? expiration = null, string? manufacturing = null) => new()
    {
        ["code"] = code, ["quantity"] = quantity, ["expirationDate"] = expiration, ["manufacturingDate"] = manufacturing,
    };

    [Fact]
    public async Task TheNfeSaysTheLotsAndSerialsOfItsItems()
    {
        await using var acbr = await FakeAcbr.Start();
        await using var api = await acbr.Api(fixture);
        var o = await api.SignUp("Loja A");
        await OpenCash(api, o);
        await NfeCompany(api, o);
        const string longCode = "LOTE-COM-NUMERO-MAIOR-QUE-20";
        var lot = await TrackedFiscal(api, o, "VAC", "lot", new JsonArray(LotOf("L1", "2", "2027-06-30", "2026-12-01"),
            LotOf(longCode, "1", "2027-01-31", "2026-11-01"), LotOf("L3", "1", "2027-03-31")));
        var serial = await TrackedFiscal(api, o, "CEL", "serial", new JsonArray(LotOf("SN1", "1"), LotOf("SN2", "1")));
        var plain = await FiscalProduct(api, o, "CABO", "19.90", "85444200");
        var sale = await api.Create(o, "/v1/sales-orders", new JsonObject
        {
            ["storeId"] = await Store(api, o), ["customerId"] = await Buyer(api, o, "SP"), ["complete"] = true,
            ["items"] = new JsonArray(
                new JsonObject
                {
                    ["productId"] = lot, ["quantity"] = "4",
                    ["lots"] = new JsonArray(LotOf("L1", "2"), LotOf(longCode, "1"), LotOf("L3", "1")),
                },
                new JsonObject { ["productId"] = serial, ["quantity"] = "2", ["lots"] = new JsonArray(LotOf("SN1", "1"), LotOf("SN2", "1")) },
                new JsonObject { ["productId"] = plain, ["quantity"] = "1" }),
            ["payments"] = new JsonArray(new JsonObject { ["paymentMethodId"] = await Method(api, o, "pix"), ["amount"] = "79.90" }),
        });
        (await api.Post($"/v1/sales-orders/{sale}/nfe", new { }, o)).Expect(202);
        var nfe = acbr.Last;
        // The lots with both dates and a short number go in the rastro group; the others, in the text of the item
        Same("""[{"nLote": "L1", "qLote": 2, "dFab": "2026-12-01", "dVal": "2027-06-30"}]""", Json.At(nfe, "infNFe.det.0.prod.rastro"));
        Assert.Equal("2.000", Json.At(nfe, "infNFe.det.0.prod.rastro.0.qLote")!.ToJsonString());
        Assert.Equal($"Lote {longCode} (1) val. 31/01/2027; Lote L3 (1) val. 31/03/2027", nfe.S("infNFe.det.0.infAdProd"));
        // A serial number is no lot: it goes in the text
        Assert.Null(Json.At(nfe, "infNFe.det.1.prod.rastro"));
        Assert.Equal("Nº de série SN1, SN2", nfe.S("infNFe.det.1.infAdProd"));
        Assert.Null(Json.At(nfe, "infNFe.det.2.prod.rastro"));
        Assert.Null(Json.At(nfe, "infNFe.det.2.infAdProd"));
    }

    [Fact]
    public async Task ARejectedNfeGivesItsNumberAgain()
    {
        await using var acbr = await FakeAcbr.Start();
        await using var api = await acbr.Api(fixture);
        var o = await api.SignUp("Loja A");
        await OpenCash(api, o);
        await NfeCompany(api, o);
        var customer = await Buyer(api, o, "SP");
        // Without NCM the NF-e is not sent
        var plain = await FiscalProduct(api, o, "SEM", "10", null);
        (await IssueSale(api, o, await Sale(api, o, customer, true, plain))).Problem(422, "fiscal_products");
        // Without a customer, neither
        (await IssueSale(api, o, await Sale(api, o, null, true, plain))).Problem(422, "fiscal_customer_required");
        // Rejected by the SEFAZ (an NCM it does not know): the number 1 is given again
        var wrong = await FiscalProduct(api, o, "ERR", "10", "99999999");
        var rejected = (await IssueSale(api, o, await Sale(api, o, customer, true, wrong))).Expect(202);
        Assert.Equal("rejected", rejected.S("status"));
        Assert.Equal("1", rejected.S("number"));
        Assert.Equal("778", rejected.S("messages.0.code"));
        // Within the state, CFOP 5102; the payment exact, as it is
        var good = await FiscalProduct(api, o, "BOM", "10", "85444200");
        Assert.Equal("1", (await IssueSale(api, o, await Sale(api, o, customer, true, good))).Expect(202).S("number"));
        Assert.Equal("5102", acbr.Last.S("infNFe.det.0.prod.CFOP"));
        // An open sale has no NF-e
        (await IssueSale(api, o, await Sale(api, o, customer, false, good))).Problem(409, "invalid_status");
        // The next new one takes 2
        Assert.Equal("2", (await IssueSale(api, o, await Sale(api, o, customer, true, good))).Expect(202).S("number"));
        Assert.Equal(1, Count((await api.Get("/v1/fiscal-documents?kind=nfe&status=rejected", o)).Expect(200)));
    }

    [Fact]
    public async Task TheCorrectionsAndTheInutilizationsOfTheNfe()
    {
        await using var acbr = await FakeAcbr.Start();
        await using var api = await acbr.Api(fixture);
        var o = await api.SignUp("Loja A");
        await OpenCash(api, o);
        await NfeCompany(api, o);
        var customer = await Buyer(api, o, "SP");
        var good = await FiscalProduct(api, o, "BOM", "10", "85444200");
        var wrong = await FiscalProduct(api, o, "ERR", "10", "99999999");
        async Task<JsonNode> Nfe(string product) => (await IssueSale(api, o, await Sale(api, o, customer, true, product))).Expect(202);
        var first = (await Nfe(good)).S("id");
        await Poll(api, TimeSpan.FromMinutes(1));
        var pending = (await Nfe(good)).S("id");
        var correction = $"/v1/fiscal-documents/{first}/correction";
        const string text = "Onde se lê Rua do Ouvidor, leia-se Rua do Ouvidor, 50, fundos.";

        // The text, the status, the kind
        (await api.Post(correction, new { text = "Curto demais" }, o)).Invalid("text");
        (await api.Post(correction, new { text = "Primeira linha da correção\nsegunda linha" }, o)).Invalid("text");
        (await api.Post($"/v1/fiscal-documents/{pending}/correction", new { text }, o)).Problem(409, "invalid_status");
        var nfse = Guid.CreateVersion7();
        await api.Exec("""
            insert into fiscal_document (tenant_id, id, kind, environment, source_type, source_id, source_code, status, amount, request, created_at)
            values ($1, $2, 'nfse', 'homologacao', 'service_order', $2, 'OS-1', 'authorized', 10, '{}', now())
            """, o.CompanyId, nfse);
        (await api.Post($"/v1/fiscal-documents/{nfse}/correction", new { text }, o)).Problem(422, "fiscal_correction_nfse");
        var seller = await api.Member(o, "seller");
        (await api.Post(correction, new { text }, seller)).Problem(403, "forbidden");

        // Sent: pending, then registered by the job, with its PDF
        var doc = (await api.Post(correction, new { text }, o)).Expect(200);
        Assert.Equal("pending", doc.S("corrections.0.status"));
        Assert.Equal("1", doc.S("corrections.0.sequence"));
        Same(JsonSerializer.Serialize(new { correcao = text }), acbr.Last);
        await Poll(api, TimeSpan.FromMinutes(1));
        doc = (await api.Get("/v1/fiscal-documents/" + first, o)).Expect(200);
        Assert.Equal("registered", doc.S("corrections.0.status"));
        Assert.Equal("135260000000001", doc.S("corrections.0.protocol"));
        var correctionId = doc.S("corrections.0.id");
        Assert.Equal("cce-1.pdf", (await api.Get($"/v1/fiscal-events/{correctionId}/pdf", o)).Expect(200).S("fileName"));
        // Refused by the SEFAZ: kept as rejected
        (await api.Post(correction, new { text = "Correção que a SEFAZ vai recusar agora" }, o)).Problem(422, "fiscal_rejected");
        doc = (await api.Get("/v1/fiscal-documents/" + first, o)).Expect(200);
        Assert.Equal("rejected", doc.S("corrections.1.status"));
        Assert.Equal("573", doc.S("corrections.1.messages.0.code"));
        (await api.Get($"/v1/fiscal-events/{doc.S("corrections.1.id")}/pdf", o)).Problem(409, "invalid_status");
        // Up to 20
        await api.Exec("""
            insert into fiscal_event (tenant_id, id, kind, environment, document_id, sequence, text, status, created_at)
            select $1, gen_random_uuid(), 'correction', 'homologacao', $2, n, 'Outra correção da nota', 'registered', now() - interval '40 days'
            from generate_series(2, 20) n
            """, o.CompanyId, Guid.Parse(first));
        (await api.Post(correction, new { text }, o)).Problem(422, "fiscal_correction_limit");

        // The inutilização: numbers the numbering passed, without a live NF-e
        var rejected = await Nfe(wrong);
        Assert.Equal("rejected", rejected.S("status"));
        Assert.Equal("3", rejected.S("number"));
        Task<Reply> Inutilize(int start, int end, string why, Session? by = null) =>
            api.Post("/v1/fiscal/inutilizations", new { start, end, reason = why }, by ?? o);
        const string reason = "Número pulado por falha na emissão";
        (await Inutilize(2, 3, reason)).Invalid("start");
        (await Inutilize(3, 4, reason)).Invalid("end");
        (await Inutilize(3, 1003, reason)).Invalid("end");
        (await Inutilize(3, 3, "Curto")).Invalid("reason");
        (await Inutilize(3, 3, reason, seller)).Problem(403, "forbidden");
        var created = await Inutilize(3, 3, reason);
        Assert.Equal("pending", created.Expect(201).S("status"));
        Assert.EndsWith("/v1/fiscal-events/" + created.Json.S("id"), created.Header("Location"));
        Same(JsonSerializer.Serialize(new
        {
            ambiente = "homologacao", cnpj = o.CompanyId, ano = DateTime.UtcNow.AddHours(-3).Year % 100, serie = 1, numero_inicial = 3,
            numero_final = 3, justificativa = reason,
        }), acbr.Last);
        (await Inutilize(3, 3, reason)).Invalid("start");
        await Poll(api, TimeSpan.FromMinutes(1));
        var list = (await api.Get("/v1/fiscal/inutilizations", o)).Expect(200);
        Assert.Equal("registered", list.S("0.status"));
        Assert.Equal("3", list.S("0.start"));
        Assert.Equal("inutilizacao-3-3.xml", (await api.Get($"/v1/fiscal-events/{list.S("0.id")}/xml", o)).Expect(200).S("fileName"));
        // The number inutilized is not given again
        Assert.Equal("4", (await Nfe(good)).S("number"));
        // Refused by the SEFAZ: the numbers stay free
        Assert.Equal("5", (await Nfe(wrong)).S("number"));
        (await Inutilize(5, 5, "Inutilização que a SEFAZ vai recusar")).Problem(422, "fiscal_rejected");
        (await Inutilize(5, 5, reason)).Expect(201);
        Assert.Equal(3, Count((await api.Get("/v1/fiscal/inutilizations", o)).Expect(200)));

        // The events count in the notas of the month: 5 NF-e, 1 NFS-e, 2 corrections and 3
        // inutilizações (the 19 corrections of 40 days ago do not)
        Assert.Equal("11", (await api.Get("/v1/billing/subscription", o)).Expect(200).S("usage.fiscalDocuments"));
        // Of another company: not found
        var b = await api.SignUp("Loja B");
        (await api.Post(correction, new { text }, b)).Problem(404, "not_found");
        (await api.Get($"/v1/fiscal-events/{correctionId}/pdf", b)).Problem(404, "not_found");
    }

    [Fact]
    public async Task ThePartsOfADeliveredOrderGetAnNfe()
    {
        await using var acbr = await FakeAcbr.Start();
        await using var api = await acbr.Api(fixture);
        var o = await api.SignUp("Loja A");
        await OpenCash(api, o);
        var cable = await FiscalProduct(api, o, "CABO", "19.90", "85444200");
        var work = await Labor(api, o);
        var customer = await Buyer(api, o, "SP");
        // 39.80 of parts and 120 of labor, 17 of discount and 5 of other expenses: 147.80
        var body = await Order(api, o, customer, new { productId = cable, quantity = "2" }, new { productId = work, quantity = "1.5" });
        (body["discountAmount"], body["otherAmount"]) = ("17", "5");
        var id = await api.Create(o, "/v1/service-orders", body);
        await Complete(api, o, id, "Troca do cabo");
        var issue = $"/v1/service-orders/{id}/nfe";
        await NfeCompany(api, o);
        (await api.Post(issue, new { }, o)).Problem(409, "invalid_status");

        var delivered = (await api.Post($"/v1/service-orders/{id}/deliver", new
        {
            payments = new object[]
            {
                new { paymentMethodId = await Method(api, o, "pix"), amount = "100", authorizationCode = "E123" },
                new { paymentMethodId = await Method(api, o, "cash"), amount = "47.80", receivedAmount = "50" },
            },
        }, o)).Expect(200);
        Assert.Equal(2, Count(delivered["payments"]));
        Assert.Equal("pix", delivered.S("payments.0.paymentMethodKind"));
        Assert.Equal("100.00", delivered.S("payments.0.amount"));
        Assert.Equal("E123", delivered.S("payments.0.authorizationCode"));
        Assert.Equal("50.00", delivered.S("payments.1.receivedAmount"));
        Assert.Equal(2, Count((await api.Get("/v1/service-orders?q=" + delivered.S("code"), o)).Expect(200)[0]!["payments"]));

        var doc = (await api.Post(issue, new { }, o)).Expect(202);
        Assert.Equal("nfe", doc.S("kind"));
        Assert.Equal("service_order", doc.S("sourceType"));
        Assert.Equal("1", doc.S("number"));
        // 39.80 − 4.23 (17 less the 12.77 of the labor) + 1.25 (5 less 3.75)
        Assert.Equal("36.82", doc.S("amount"));
        var nfe = acbr.Last;
        Assert.Equal(1, Count(Json.At(nfe, "infNFe.det")));
        Assert.Equal("CABO", nfe.S("infNFe.det.0.prod.cProd"));
        Assert.Equal("5102", nfe.S("infNFe.det.0.prod.CFOP"));
        Assert.Equal("UN", nfe.S("infNFe.det.0.prod.uCom"));
        Same("4.23", Json.At(nfe, "infNFe.det.0.prod.vDesc"));
        Same("1.25", Json.At(nfe, "infNFe.det.0.prod.vOutro"));
        Same("36.82", Json.At(nfe, "infNFe.total.ICMSTot.vNF"));
        Same("1", Json.At(nfe, "infNFe.ide.indPres"));
        Same("1", Json.At(nfe, "infNFe.ide.idDest"));
        // The payments of the order in proportion: 100 and 47.80 of 147.80 on 36.82, no change
        Same("""
            {"detPag": [{"indPag": 0, "tPag": "17", "vPag": 24.91, "card": {"tpIntegra": 2, "cAut": "E123"}},
            {"indPag": 0, "tPag": "01", "vPag": 11.91}]}
            """, Json.At(nfe, "infNFe.pag"));
        Assert.Contains("OS " + delivered.S("code"), nfe.S("infNFe.infAdic.infCpl"));
        (await api.Post(issue, new { }, o)).Problem(409, "fiscal_document_exists");
        // The NFS-e of the labor still goes: one live nota of each kind
        (await api.Put("/v1/fiscal/settings", new { nfse = new { enabled = true, nationalCode = "14.01.01", issRate = "2" } }, o)).Expect(200);
        Assert.Equal("nfse", (await api.Post($"/v1/service-orders/{id}/nfse", new { }, o)).Expect(202).S("kind"));
        await Poll(api, TimeSpan.FromMinutes(1));
        Assert.Equal("authorized", (await api.Get("/v1/fiscal-documents/" + doc.S("id"), o)).Expect(200).S("status"));

        // An order of labor only has no NF-e
        var only = await api.Create(o, "/v1/service-orders", await Order(api, o, customer, new { productId = work, quantity = "1" }));
        await Complete(api, o, only, "Feito");
        (await api.Post($"/v1/service-orders/{only}/deliver", new
        {
            payments = new[] { new { paymentMethodId = await Method(api, o, "pix"), amount = "80" } },
        }, o)).Expect(200);
        (await api.Post($"/v1/service-orders/{only}/nfe", new { }, o)).Problem(422, "fiscal_no_products");
        // Another company does not see the order
        (await api.Post(issue, new { }, await api.SignUp("Loja B"))).Problem(404, "not_found");
    }

    [Fact]
    public async Task ThePlatformIssuesTheNfseOfAPaidInvoice()
    {
        const string issuerCnpj = "11444777000161";
        await using var acbr = await FakeAcbr.Start();
        await using var api = await acbr.Api(fixture);
        try
        {
            var (op, _, _, _) = await api.Operator();
            var o = await api.SignUp("Loja Assinante");
            await Company(api, o);
            var end = (await api.Get("/v1/billing/subscription", o)).Expect(200).Instant("trialEndsAt");
            await api.Cycle(o.CompanyId, end.AddDays(-5).AddHours(1));
            var invoices = (await api.Get("/v1/billing/invoices", o)).Expect(200);
            var first = invoices.S("0.id");
            Assert.Null(invoices[0]!["nfse"]);

            // Admin › Fiscal: only operators; what the issuer lacks
            (await api.Get("/v1/platform/fiscal/settings", o)).Problem(401, "token_invalid");
            var settings = (await api.Get("/v1/platform/fiscal/settings", op)).Expect(200);
            Same("""["cnpj", "legalName", "email", "address", "municipalRegistration", "nationalCode", "certificate"]""", settings["missing"]);
            Assert.Equal("Licença de uso do software decisao.net (SaaS)", settings.S("nfse.description"));
            (await api.Put("/v1/platform/fiscal/settings", new { cnpj = "11444777000100" }, op)).Invalid("cnpj");
            // Paid before the emission is on: no NFS-e (the operator issues it later)
            (await api.Post($"/v1/platform/invoices/{first}/mark-paid", new { note = "Pix na conta" }, op)).Expect(200);
            Assert.Null((await api.Get("/v1/billing/invoices/" + first, o)).Expect(200)["nfse"]);
            (await api.Post($"/v1/platform/invoices/{first}/nfse", new { }, op)).Problem(422, "fiscal_not_ready");
            settings = (await api.Put("/v1/platform/fiscal/settings", new
            {
                cnpj = "11.444.777/0001-61", legalName = "Decisão Sistemas Ltda", tradeName = "decisao.net", municipalRegistration = "99887",
                taxRegime = "simples_nacional", email = "fiscal@decisao.net",
                address = new
                {
                    zipCode = "01310-100", street = "Avenida Paulista", number = "1000", district = "Bela Vista", city = "São Paulo",
                    cityIbgeCode = "3550308", state = "SP",
                },
                nfse = new { enabled = true, nationalCode = "01.05.01", issRate = "2" },
            }, op)).Expect(200);
            Assert.Equal(issuerCnpj, settings.S("cnpj"));
            Same("""["certificate"]""", settings["missing"]);
            Assert.NotNull(settings["syncedAt"]);
            Assert.Equal("Decisão Sistemas Ltda", acbr.Empresas[issuerCnpj].S("nome_razao_social"));
            Same("""{"opSimpNac": 3, "regApTribSN": 1, "regEspTrib": 0}""", acbr.Nfse[issuerCnpj]["regTrib"]);
            (await api.Put("/v1/platform/fiscal/settings", new { nfse = new { environment = "producao" } }, op)).Invalid("confirmProduction");
            // The certificate of decisao.net: another CNPJ is refused, its own kept
            (await Certificate(api, "/v1/platform/fiscal/certificate", op, "outro")).Invalid("file");
            var certificate = (await Certificate(api, "/v1/platform/fiscal/certificate", op, "senha")).Expect(200);
            Assert.Equal(issuerCnpj, certificate.S("certificate.cnpj"));
            Same("[]", certificate["missing"]);
            Assert.True(acbr.HasCertificate(issuerCnpj));
            // With the certificate, the CNPJ stays
            (await api.Put("/v1/platform/fiscal/settings", new { cnpj = "11222333000181" }, op)).Invalid("cnpj");

            // The invoice paid before: issued by the operator, sent at once
            var doc = (await api.Post($"/v1/platform/invoices/{first}/nfse", new { }, op)).Expect(202);
            Assert.Equal("pending", doc.S("status"));
            Assert.Equal("invoice", doc.S("sourceType"));
            Assert.Equal(o.CompanyId, doc.S("companyId"));
            Assert.Equal("79.90", doc.S("amount"));
            var dps = acbr.Last;
            Assert.Equal(issuerCnpj, dps.S("infDPS.prest.CNPJ"));
            Assert.Equal(o.CompanyId, dps.S("infDPS.toma.CNPJ"));
            Assert.Equal("fiscal@loja.com.br", dps.S("infDPS.toma.email"));
            Assert.Equal("3550308", dps.S("infDPS.toma.end.endNac.cMun"));
            Assert.Equal("010501", dps.S("infDPS.serv.cServ.cTribNac"));
            Same("79.9", Json.At(dps, "infDPS.valores.vServPrest.vServ"));
            (await api.Post($"/v1/platform/invoices/{first}/nfse", new { }, op)).Problem(409, "fiscal_document_exists");
            await Poll(api, TimeSpan.FromMinutes(1));
            var documents = (await api.Get("/v1/platform/fiscal-documents?invoiceId=" + first, op)).Expect(200);
            Assert.Equal(1, Count(documents));
            Assert.Equal("authorized", documents.S("0.status"));
            Assert.Equal("101", documents.S("0.number"));

            // The company sees it on the invoice and downloads it; another company does not
            var invoice = (await api.Get("/v1/billing/invoices/" + first, o)).Expect(200);
            Assert.Equal("authorized", invoice.S("nfse.status"));
            Assert.Equal("101", invoice.S("nfse.number"));
            Assert.Equal("nfse-101.pdf", (await api.Get($"/v1/billing/invoices/{first}/nfse/pdf", o)).Expect(200).S("fileName"));
            (await api.Get($"/v1/billing/invoices/{first}/nfse/pdf", await api.SignUp("Loja Outra"))).Problem(404, "not_found");

            // The next invoice: its NFS-e is pending once it is paid, the job sends it
            await api.Cycle(o.CompanyId, end.AddHours(1));
            var next = (await api.Get("/v1/billing/subscription", o)).Expect(200).Instant("periodEnd");
            await api.Cycle(o.CompanyId, next.AddDays(-5).AddHours(1));
            var second = (await api.Get("/v1/billing/invoices", o)).Expect(200).S("0.id");
            Assert.NotEqual(first, second);
            Assert.Equal("paid", (await api.Post($"/v1/platform/invoices/{second}/mark-paid", new { note = "Boleto" }, op)).Expect(200).S("status"));
            Assert.Equal("pending", (await api.Get("/v1/billing/invoices/" + second, o)).Expect(200).S("nfse.status"));
            var sent = acbr.Sent.Count;
            await Poll(api, TimeSpan.FromMinutes(1));
            await Poll(api, TimeSpan.FromMinutes(2));
            Assert.Equal(sent + 1, acbr.Sent.Count);
            Assert.Equal("authorized", (await api.Get("/v1/billing/invoices/" + second, o)).Expect(200).S("nfse.status"));

            // A refunded invoice: the operator cancels its NFS-e and may issue it again
            var id = documents.S("0.id");
            var cancel = $"/v1/platform/fiscal-documents/{id}/cancel";
            (await api.Post(cancel, new { reason = "curto" }, op)).Invalid("reason");
            (await api.Post(cancel, new { reason = "Pode recusar o cancelamento" }, op)).Problem(422, "fiscal_rejected");
            Assert.Equal("cancelling", (await api.Post(cancel, new { reason = "Fatura estornada ao cliente" }, op)).Expect(200).S("status"));
            Assert.Equal("cancelled", (await api.Post($"/v1/platform/fiscal-documents/{id}/refresh", new { }, op)).Expect(200).S("status"));
            Assert.Equal("pending", (await api.Post($"/v1/platform/invoices/{first}/nfse", new { }, op)).Expect(202).S("status"));
            Assert.Equal(3, Count((await api.Get("/v1/platform/fiscal-documents?companyId=" + o.CompanyId, op)).Expect(200)));
            // The certificate removed: nothing more is issued
            (await api.Delete("/v1/platform/fiscal/certificate", op)).Expect(204);
            Same("""["certificate"]""", (await api.Get("/v1/platform/fiscal/settings", op)).Expect(200)["missing"]);
        }
        finally
        {
            // The issuer is one global row: gone after the test, with its documents
            await api.Exec("delete from platform_fiscal_document");
            await api.Exec("delete from platform_fiscal_settings");
        }
    }

    [Fact]
    public async Task ThePlanLimitsTheNotasOfTheMonth()
    {
        await using var acbr = await FakeAcbr.Start();
        await using var api = await acbr.Api(fixture);
        var (op, _, _, _) = await api.Operator();
        var code = "e2e-" + Values.Unique();
        (await api.Post("/v1/platform/plans", new { code, name = "Notas", price = "29.90", maxFiscalDocuments = 0 }, op))
            .Invalid("maxFiscalDocuments");
        var plan = (await api.Post("/v1/platform/plans", new { code, name = "Notas", price = "29.90", maxFiscalDocuments = 2 }, op)).Expect(201);
        Assert.Equal("2", plan.S("maxFiscalDocuments"));
        var o = await api.SignUp("Loja A");
        (await api.Post($"/v1/platform/companies/{o.CompanyId}/subscription/plan", new { planId = plan.S("id") }, op)).Expect(200);
        var sub = (await api.Get("/v1/billing/subscription", o)).Expect(200);
        Assert.Equal("2", sub.S("plan.maxFiscalDocuments"));
        Assert.Equal("0", sub.S("usage.fiscalDocuments"));

        await NfseCompany(api, o);
        var customer = await Carlos(api, o, contact: false);
        var work = await Labor(api, o);
        async Task<string> Completed()
        {
            var id = await api.Create(o, "/v1/service-orders", await Order(api, o, customer, new { productId = work, quantity = "1" }));
            await Complete(api, o, id, "Feito");
            return id;
        }
        var (first, second, third) = (await Completed(), await Completed(), await Completed());
        (await api.Post($"/v1/service-orders/{first}/nfse", new { }, o)).Expect(202);
        // Refused by the ACBr API: it is spent too
        (await api.Put("/v1/fiscal/settings", new { nfse = new { nationalCode = "99.01.01" } }, o)).Expect(200);
        Assert.Equal("error", (await api.Post($"/v1/service-orders/{second}/nfse", new { }, o)).Expect(202).S("status"));
        (await api.Put("/v1/fiscal/settings", new { nfse = new { nationalCode = "14.01.01" } }, o)).Expect(200);
        Assert.Equal("2", (await api.Get("/v1/billing/subscription", o)).Expect(200).S("usage.fiscalDocuments"));
        var limit = (await api.Post($"/v1/service-orders/{third}/nfse", new { }, o)).Problem(409, "plan_limit");
        Assert.Equal("O plano Notas permite 2 notas por mês. Troque de plano em Configurações > Assinatura.", limit.S("detail"));
        (await api.Post($"/v1/service-orders/{second}/nfse", new { }, o)).Problem(409, "plan_limit");
        // Reading them again does not count
        var list = (await api.Get("/v1/fiscal-documents?sourceId=" + first, o)).Expect(200);
        (await api.Post($"/v1/fiscal-documents/{list.S("0.id")}/refresh", new { }, o)).Expect(200);

        // The notas of the month before do not count
        await api.Exec("update fiscal_document set created_at = created_at - interval '40 days' where tenant_id = $1", o.CompanyId);
        Assert.Equal("0", (await api.Get("/v1/billing/subscription", o)).Expect(200).S("usage.fiscalDocuments"));
        (await api.Post($"/v1/service-orders/{third}/nfse", new { }, o)).Expect(202);
        Assert.Equal("1", (await api.Get("/v1/billing/subscription", o)).Expect(200).S("usage.fiscalDocuments"));
    }

    [Fact]
    public async Task TheServiceCodesComeFromTheNationalList()
    {
        await using var acbr = await FakeAcbr.Start();
        await using var api = await acbr.Api(fixture);
        var o = await api.SignUp("Loja A");
        (await api.Get("/v1/utils/service-codes")).Expect(401);
        var first = (await api.Get("/v1/utils/service-codes", o)).Expect(200);
        Assert.Equal(20, Count(first));
        Assert.Equal("010101", first.S("0.code"));
        Assert.Equal("Serviços de Informática e congêneres", first.S("0.item"));
        Assert.Equal(["140101", "140201", "140301", "140401", "140501", "140601", "140701", "140801", "140901"],
            (await api.Get("/v1/utils/service-codes?q=14.0", o)).Expect(200).All("code"));
        Assert.Equal("140201", (await api.Get("/v1/utils/service-codes?q=assistencia+tecnica", o)).Expect(200).S("0.code"));
        Assert.Equal("Assistência técnica.", (await api.Get("/v1/utils/service-codes/14.02.01", o)).Expect(200).S("description"));
        (await api.Get("/v1/utils/service-codes/999999", o)).Problem(404, "not_found");

        // The service: a code of the list, kept with 6 digits
        var service = new JsonObject
        {
            ["sku"] = "AT", ["name"] = "Assistência técnica", ["kind"] = "service", ["unitId"] = await Unit(api, o, "HR"), ["salePrice"] = "80",
            ["serviceCode"] = "123456",
        };
        (await api.Post("/v1/products", service, o)).Invalid("serviceCode");
        service["serviceCode"] = "14.02.01";
        var product = (await api.Post("/v1/products", service, o)).Expect(201);
        Assert.Equal("140201", product.S("serviceCode"));
        var work = product.S("id");
        await Company(api, o);
        (await api.Put("/v1/fiscal/settings", new { nfse = new { nationalCode = "123456" } }, o)).Invalid("nfse.nationalCode");

        // The order keeps the code of the service when the item is saved
        await NfseCompany(api, o);
        var id = await api.Create(o, "/v1/service-orders", await Order(api, o, await Buyer(api, o, "SP"),
            new { productId = await Part(api, o), quantity = "1" }, new { productId = work, quantity = "1" }));
        var order = (await api.Get("/v1/service-orders/" + id, o)).Expect(200);
        Assert.Null(order["items"]![0]!["serviceCode"]);
        Assert.Equal("140201", order.S("items.1.serviceCode"));
        service["serviceCode"] = "14.01.01";
        (await api.Put("/v1/products/" + work, service, o)).Expect(204);
        Assert.Equal("140201", (await api.Get("/v1/service-orders/" + id, o)).Expect(200).S("items.1.serviceCode"));
        await Complete(api, o, id, "Feito");
        (await api.Post($"/v1/service-orders/{id}/nfse", new { }, o)).Expect(202);
        Assert.Equal("140201", acbr.Last.S("infDPS.serv.cServ.cTribNac"));
    }

    // ---- the NFC-e of a sale at the counter (docs/11 §14): the settings with the CSC, the nota of
    // the consumer, its numbering apart from the NF-e, the QR code for the coupon and the inutilização

    [Fact]
    public async Task TheNfceSettingsGoToTheAcbrApi()
    {
        await using var acbr = await FakeAcbr.Start();
        await using var api = await acbr.Api(fixture);
        var o = await api.SignUp("Loja A");
        var settings = (await api.Get("/v1/fiscal/settings", o)).Expect(200);
        Same("""
            {"enabled": false, "environment": "homologacao", "series": 1, "nextNumberHomologacao": 1, "nextNumberProducao": 1,
            "cscId": null, "cscSet": false}
            """, settings["nfce"]);
        await NfeCompany(api, o);
        // The CSC: the id and the code together; the code is kept sealed and never answered
        (await api.Put("/v1/fiscal/settings", new { nfce = new { enabled = true, cscId = 1 } }, o)).Invalid("nfce.csc");
        (await api.Put("/v1/fiscal/settings", new { nfce = new { cscId = 0, csc = "X" } }, o)).Invalid("nfce.cscId");
        var saved = (await api.Put("/v1/fiscal/settings", new
        {
            nfce = new { enabled = true, series = 2, cscId = 1, csc = "A1B2C3D4-E5F6-4747-8888-999900001111" },
        }, o)).Expect(200);
        Same("""
            {"enabled": true, "environment": "homologacao", "series": 2, "nextNumberHomologacao": 1, "nextNumberProducao": 1,
            "cscId": 1, "cscSet": true}
            """, saved["nfce"]);
        Assert.DoesNotContain("A1B2C3D4",
            await api.Scalar<string>("select nfce_csc_sealed from fiscal_settings where tenant_id = $1", o.CompanyId) ?? "A1B2C3D4");
        Same("""{"CRT": 1, "ambiente": "homologacao", "sefaz": {"id_csc": 1, "csc": "A1B2C3D4-E5F6-4747-8888-999900001111"}}""",
            acbr.Nfce[o.CompanyId]);
        // Without the CSC, the QR code of version 3
        var cleared = (await api.Put("/v1/fiscal/settings", new { nfce = new { csc = "" } }, o)).Expect(200);
        Assert.Equal("null", cleared.S("nfce.cscId"));
        Same("""{"id_csc": 0, "csc": ""}""", acbr.Nfce[o.CompanyId]["sefaz"]);
        // Production is confirmed
        (await api.Put("/v1/fiscal/settings", new { nfce = new { environment = "producao" } }, o)).Invalid("confirmProduction");
    }

    /// <summary>
    /// A completed sale of the product (2 × 19.90) at the channel, 5 of freight, paid in cash (44.80,
    /// 50 given)
    /// </summary>
    private static async Task<string> CounterSale(TestApi api, Session o, string product, string channel, string? customer) =>
        await api.Create(o, "/v1/sales-orders", new JsonObject
        {
            ["storeId"] = await Store(api, o), ["channel"] = channel, ["customerId"] = customer, ["freightAmount"] = "5", ["complete"] = true,
            ["items"] = new JsonArray(new JsonObject { ["productId"] = product, ["quantity"] = "2" }),
            ["payments"] = new JsonArray(new JsonObject
            {
                ["paymentMethodId"] = await Method(api, o, "cash"), ["amount"] = "44.80", ["receivedAmount"] = "50",
            }),
        });

    [Fact]
    public async Task AnNfceIsIssuedFromASaleAtTheCounter()
    {
        await using var acbr = await FakeAcbr.Start();
        await using var api = await acbr.Api(fixture);
        var o = await api.SignUp("Loja A");
        await OpenCash(api, o);
        var product = await FiscalProduct(api, o, "CABO", "19.90", "85444200");
        var sale = await CounterSale(api, o, product, "pos", null);
        var issue = $"/v1/sales-orders/{sale}/nfce";
        var print = (await api.Get($"/v1/sales-orders/{sale}/print", o)).Expect(200);
        Assert.True(print.AsObject().ContainsKey("nfce"));
        Assert.Null(print["nfce"]);
        await NfeCompany(api, o);
        (await api.Post(issue, new { }, o)).Problem(422, "fiscal_not_ready");
        (await api.Put("/v1/fiscal/settings", new { nfce = new { enabled = true } }, o)).Expect(200);
        var doc = (await api.Post(issue, new { }, o)).Expect(202);
        Assert.Equal("nfce", doc.S("kind"));
        Assert.Equal("pending", doc.S("status"));
        Assert.Equal("1", doc.S("series"));
        Assert.Equal("1", doc.S("number"));
        Assert.Equal("44.80", doc.S("amount"));
        Assert.Equal("null", doc.S("customerName"));
        var docId = doc.S("id");
        var body = acbr.Last;
        Same("65", Json.At(body, "infNFe.ide.mod"));
        Same("4", Json.At(body, "infNFe.ide.tpImp"));
        Same("1", Json.At(body, "infNFe.ide.indFinal"));
        Same("1", Json.At(body, "infNFe.ide.indPres"));
        Same("1", Json.At(body, "infNFe.ide.idDest"));
        Assert.Null(Json.At(body, "infNFe.ide.indIntermed"));
        // The consumer not identified: no dest
        Assert.Null(Json.At(body, "infNFe.dest"));
        // In homologação, the first item has the text the SEFAZ requires
        Assert.Equal("NOTA FISCAL EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL", body.S("infNFe.det.0.prod.xProd"));
        Assert.Equal("5102", body.S("infNFe.det.0.prod.CFOP"));
        // The freight goes with the other expenses
        Assert.Null(Json.At(body, "infNFe.det.0.prod.vFrete"));
        Same("5", Json.At(body, "infNFe.det.0.prod.vOutro"));
        Same("0", Json.At(body, "infNFe.total.ICMSTot.vFrete"));
        Same("44.8", Json.At(body, "infNFe.total.ICMSTot.vNF"));
        Same("9", Json.At(body, "infNFe.transp.modFrete"));
        Same("""{"detPag": [{"indPag": 0, "tPag": "01", "vPag": 50}], "vTroco": 5.2}""", Json.At(body, "infNFe.pag"));
        // One nota of goods per sale
        (await api.Post(issue, new { }, o)).Problem(409, "fiscal_document_exists");
        (await api.Put("/v1/fiscal/settings", new { nfe = new { enabled = true } }, o)).Expect(200);
        (await api.Post($"/v1/sales-orders/{sale}/nfe", new { }, o)).Problem(409, "fiscal_document_exists");
        // Authorized: the QR code and the consultation from its XML, for the coupon
        await Poll(api, TimeSpan.FromMinutes(1));
        var authorized = (await api.Get("/v1/fiscal-documents/" + docId, o)).Expect(200);
        Assert.Equal("authorized", authorized.S("status"));
        Assert.Equal("35261112345678000195650010000000011000000017", authorized.S("accessKey"));
        Assert.StartsWith("https://www.homologacao.nfce.fazenda.sp.gov.br/qrcode?p=", authorized.S("qrCode"));
        Assert.Equal("https://www.homologacao.nfce.fazenda.sp.gov.br/consulta", authorized.S("consultUrl"));
        Assert.Equal("nfce-1.pdf", (await api.Get($"/v1/fiscal-documents/{docId}/pdf", o)).Expect(200).S("fileName"));
        // The coupon of the sale prints it
        var printed = (await api.Get($"/v1/sales-orders/{sale}/print", o)).Expect(200)["nfce"];
        Assert.Equal("1", printed.S("number"));
        Assert.Equal("35261112345678000195650010000000011000000017", printed.S("accessKey"));
        Assert.Equal("https://www.homologacao.nfce.fazenda.sp.gov.br/consulta", printed.S("consultUrl"));
        Assert.Equal("homologacao", printed.S("environment"));
        (await api.Post($"/v1/fiscal-documents/{docId}/email", new { emails = new[] { "ana@cliente.com.br" } }, o)).Expect(204);
        Assert.Equal(1, Count((await api.Get("/v1/fiscal-documents?kind=nfce", o)).Expect(200)));
        // No carta de correção
        (await api.Post($"/v1/fiscal-documents/{docId}/correction", new { text = "Correção da descrição do produto vendido" }, o))
            .Problem(422, "fiscal_correction_nfce");
        // The cancellation, then another NFC-e takes the next number of its own numbering
        Assert.Equal("cancelling",
            (await api.Post($"/v1/fiscal-documents/{docId}/cancel", new { reason = "Venda lançada em duplicidade" }, o)).Expect(200).S("status"));
        Assert.Equal("cancelled", (await api.Post($"/v1/fiscal-documents/{docId}/refresh", new { }, o)).Expect(200).S("status"));
        Assert.Equal("2", (await api.Post(issue, new { }, o)).Expect(202).S("number"));
        // The NF-e has its own numbering
        var other = await CounterSale(api, o, product, "counter", await Buyer(api, o, "SP"));
        Assert.Equal("1", (await api.Post($"/v1/sales-orders/{other}/nfe", new { }, o)).Expect(202).S("number"));
    }

    [Fact]
    public async Task TheNfceNamesTheConsumerAndRefusesASaleNotPresent()
    {
        await using var acbr = await FakeAcbr.Start();
        await using var api = await acbr.Api(fixture);
        var o = await api.SignUp("Loja A");
        await OpenCash(api, o);
        await NfeCompany(api, o);
        (await api.Put("/v1/fiscal/settings", new { nfce = new { enabled = true } }, o)).Expect(200);
        var product = await FiscalProduct(api, o, "CABO", "19.90", "85444200");
        // The customer with its CPF: in homologação, the name the SEFAZ requires; never a contributor
        var sale = await CounterSale(api, o, product, "field", await Buyer(api, o, "RJ"));
        var doc = (await api.Post($"/v1/sales-orders/{sale}/nfce", new { }, o)).Expect(202);
        Assert.Equal("Ana Lima", doc.S("customerName"));
        var body = acbr.Last;
        Assert.Equal("52998224725", body.S("infNFe.dest.CPF"));
        Assert.Equal("NF-E EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL", body.S("infNFe.dest.xNome"));
        Same("9", Json.At(body, "infNFe.dest.indIEDest"));
        Assert.Equal("RJ", body.S("infNFe.dest.enderDest.UF"));
        // Out of the store: presencial fora do estabelecimento, within the state all the same
        Same("5", Json.At(body, "infNFe.ide.indPres"));
        Same("1", Json.At(body, "infNFe.ide.idDest"));
        Assert.Equal("5102", body.S("infNFe.det.0.prod.CFOP"));
        // A sale online has no NFC-e
        var online = await CounterSale(api, o, product, "online", null);
        (await api.Post($"/v1/sales-orders/{online}/nfce", new { }, o)).Problem(422, "fiscal_nfce_channel");
    }

    [Fact]
    public async Task TheNumbersOfTheNfceAreInutilizedApart()
    {
        await using var acbr = await FakeAcbr.Start();
        await using var api = await acbr.Api(fixture);
        var o = await api.SignUp("Loja A");
        await NfeCompany(api, o);
        (await api.Put("/v1/fiscal/settings", new { nfce = new { enabled = true, nextNumberHomologacao = 10 } }, o)).Expect(200);
        const string reason = "Números pulados na troca do sistema";
        // The NF-e has used none yet; the NFC-e is at 10
        (await api.Post("/v1/fiscal/inutilizations", new { start = 5, end = 9, reason }, o)).Invalid("end");
        (await api.Post("/v1/fiscal/inutilizations", new { model = "nfse", start = 5, end = 9, reason }, o)).Invalid("model");
        var created = (await api.Post("/v1/fiscal/inutilizations", new { model = "nfce", start = 5, end = 9, reason }, o)).Expect(201);
        Assert.Equal("nfce", created.S("model"));
        Assert.Equal("pending", created.S("status"));
        // Sent to the inutilizações of the NFC-e
        Assert.StartsWith("inutc-", await api.Scalar<string>("select acbr_id from fiscal_event where tenant_id = $1", o.CompanyId));
        (await api.Post("/v1/fiscal/inutilizations", new { model = "nfce", start = 9, end = 9, reason }, o)).Invalid("start");
        Assert.Equal("nfce", (await api.Get("/v1/fiscal/inutilizations", o)).Expect(200).S("0.model"));
    }

    // ---- the NFC-e in contingência off-line (docs/11 §14.6): the PDV with a series of its own, the
    // nota it numbered and printed without the internet, taken with its key, and sent again with the
    // same key after a rejection

    /// <summary>The access key of an NFC-e off-line in São Paulo (35), as the PDV makes it</summary>
    private static string ContingencyKey(string cnpj, DateTime issued, int series, int number, string code)
    {
        var key = string.Create(CultureInfo.InvariantCulture,
            $"35{issued.AddHours(-3):yyMM}{cnpj}65{series:000}{number:000000000}9{code}");
        int sum = 0, weight = 2;
        for (var i = key.Length - 1; i >= 0; i--)
        {
            sum += (key[i] - '0') * weight;
            if (++weight > 9)
            {
                weight = 2;
            }
        }
        var rest = sum % 11;
        return key + (rest > 1 ? 11 - rest : 0).ToString(CultureInfo.InvariantCulture);
    }

    private static string Rfc3339(DateTime utc) => utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string Brt(DateTime utc) => utc.AddHours(-3).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) + "-03:00";

    /// <summary>The second, as the PDV writes it</summary>
    private static DateTime Second(DateTime utc) => new(utc.Ticks - utc.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);

    [Fact]
    public async Task APdvIssuesTheNfceInContingency()
    {
        await using var acbr = await FakeAcbr.Start();
        await using var api = await acbr.Api(fixture);
        var o = await api.SignUp("Loja A");
        await OpenCash(api, o);
        await NfeCompany(api, o);
        (await api.Put("/v1/fiscal/settings", new { nfce = new { enabled = true } }, o)).Expect(200);
        var product = await FiscalProduct(api, o, "CABO", "19.90", "85444200");
        // The PDV gets the first series free (1 is the one of the API); not available before the
        // state's addresses are known from an NFC-e online
        var pdv = Guid.CreateVersion7().ToString();
        (await api.Put($"/v1/fiscal/nfce-stations/{pdv}", new { name = " " }, o)).Invalid("name");
        var first = (await api.Put($"/v1/fiscal/nfce-stations/{pdv}", new { name = "Caixa 1" }, o)).Expect(201);
        Assert.Equal("2", first.S("series"));
        Assert.Equal("1", first.S("nextNumber"));
        Assert.Equal("false", first.S("available"));
        Assert.Contains("online", first.S("reason"));
        var again = (await api.Put($"/v1/fiscal/nfce-stations/{pdv}", new { name = "Caixa 1 (frente)" }, o)).Expect(200);
        Assert.Equal("2", again.S("series"));
        Assert.Equal("Caixa 1 (frente)", again.S("name"));
        Assert.Equal("3", (await api.Put($"/v1/fiscal/nfce-stations/{Guid.CreateVersion7()}", new { name = "Caixa 2" }, o)).Expect(201).S("series"));
        Assert.Equal(["2", "3"], (await api.Get("/v1/fiscal/nfce-stations", o)).Expect(200).All("series"));
        Assert.Equal("Caixa 1 (frente)", (await api.Get($"/v1/fiscal/nfce-stations/{pdv}", o)).Expect(200).S("name"));
        // The PDV of another company is not found
        var other = await api.SignUp("Loja B");
        (await api.Get($"/v1/fiscal/nfce-stations/{pdv}", other)).Problem(404, "not_found");
        Assert.Equal(0, Count((await api.Get("/v1/fiscal/nfce-stations", other)).Expect(200)));
        // The series of a PDV is not the one of the API
        (await api.Put("/v1/fiscal/settings", new { nfce = new { series = 2 } }, o)).Invalid("nfce.series");
        // An NFC-e online brings the addresses of the state
        var online = await CounterSale(api, o, product, "pos", null);
        (await api.Post($"/v1/sales-orders/{online}/nfce", new { }, o)).Expect(202);
        await Poll(api, TimeSpan.FromMinutes(1));
        var ready = (await api.Put($"/v1/fiscal/nfce-stations/{pdv}", new { name = "Caixa 1" }, o)).Expect(200);
        Assert.Equal("true", ready.S("available"));
        Assert.Equal("null", ready.S("reason"));
        Assert.Equal("https://www.homologacao.nfce.fazenda.sp.gov.br/qrcode", ready.S("qrCodeUrl"));
        Assert.Equal("https://www.homologacao.nfce.fazenda.sp.gov.br/consulta", ready.S("consultUrl"));
        Assert.Equal("35", ready.S("ufCode"));
        Assert.Equal(o.CompanyId, ready.S("cnpj"));
        Assert.Equal("homologacao", ready.S("environment"));

        // The sale off-line: the PDV numbered it, made the key and printed the DANFE
        var sale = await CounterSale(api, o, product, "desktop", null);
        var issued = Second(DateTime.UtcNow.AddHours(-1));
        var key = ContingencyKey(o.CompanyId, issued, 2, 1, "12345678");
        var qr = $"https://www.homologacao.nfce.fazenda.sp.gov.br/qrcode?p={key}|3|2|{issued:dd}|44.80|||c2lnbmF0dXJl";
        JsonObject Contingency() => new()
        {
            ["station"] = pdv, ["number"] = 1, ["code"] = "12345678", ["issuedAt"] = Rfc3339(issued),
            ["enteredAt"] = Rfc3339(issued.AddMinutes(-1)), ["reason"] = "Sem conexão com a internet no caixa", ["accessKey"] = key,
            ["qrCode"] = qr,
        };
        var issue = $"/v1/sales-orders/{sale}/nfce";
        JsonObject With(string name, JsonNode? value)
        {
            var c = Contingency();
            c[name] = value;
            return new JsonObject { ["contingency"] = c };
        }
        (await api.Post(issue, With("reason", "Sem rede"), o)).Invalid("contingency.reason");
        (await api.Post(issue, With("code", "1234"), o)).Invalid("contingency.code");
        (await api.Post(issue, With("station", Guid.CreateVersion7().ToString()), o)).Invalid("contingency.station");
        (await api.Post(issue, With("issuedAt", Rfc3339(DateTime.UtcNow.AddHours(1))), o)).Invalid("contingency.issuedAt");
        var wrong = ContingencyKey(o.CompanyId, issued, 2, 2, "12345678");
        var mismatch = With("accessKey", wrong);
        mismatch["contingency"]!["qrCode"] = qr.Replace(key, wrong, StringComparison.Ordinal);
        (await api.Post(issue, mismatch, o)).Problem(422, "fiscal_contingency_key");
        (await api.Post($"/v1/sales-orders/{sale}/nfe", new JsonObject { ["contingency"] = Contingency() }, o)).Invalid("contingency");
        var doc = (await api.Post(issue, new JsonObject { ["contingency"] = Contingency() }, o)).Expect(202);
        Assert.Equal("2", doc.S("series"));
        Assert.Equal("1", doc.S("number"));
        Assert.Equal(key, doc.S("accessKey"));
        Assert.Equal("true", doc.S("contingency"));
        var body = acbr.Last;
        Assert.Equal("NFe" + key, body.S("infNFe.Id"));
        Same("9", Json.At(body, "infNFe.ide.tpEmis"));
        Assert.Equal("12345678", body.S("infNFe.ide.cNF"));
        Same("2", Json.At(body, "infNFe.ide.serie"));
        Same("1", Json.At(body, "infNFe.ide.nNF"));
        Assert.Equal("Sem conexão com a internet no caixa", body.S("infNFe.ide.xJust"));
        Assert.Equal(Brt(issued), body.S("infNFe.ide.dhEmi"));
        Assert.Equal(Brt(issued.AddMinutes(-1)), body.S("infNFe.ide.dhCont"));
        Assert.Equal(qr, body.S("infNFeSupl.qrCode"));
        Assert.Equal("https://www.homologacao.nfce.fazenda.sp.gov.br/consulta", body.S("infNFeSupl.urlChave"));
        await Poll(api, TimeSpan.FromMinutes(1));
        var authorized = (await api.Get("/v1/fiscal-documents/" + doc.S("id"), o)).Expect(200);
        Assert.Equal("authorized", authorized.S("status"));
        Assert.Equal(key, authorized.S("accessKey"));
        Same("""[{"code": "100", "description": "Autorizado o uso da NF-e", "correction": null}]""", authorized["messages"]);
        Assert.Equal("true", (await api.Get($"/v1/sales-orders/{sale}/print", o)).Expect(200).S("nfce.contingency"));
        Assert.Equal("false", (await api.Get($"/v1/sales-orders/{online}/print", o)).Expect(200).S("nfce.contingency"));
        // The next number of the PDV, and its number is not taken twice
        Assert.Equal("2", (await api.Put($"/v1/fiscal/nfce-stations/{pdv}", new { name = "Caixa 1" }, o)).Expect(200).S("nextNumber"));
        var another = await CounterSale(api, o, product, "desktop", null);
        (await api.Post($"/v1/sales-orders/{another}/nfce", new JsonObject { ["contingency"] = Contingency() }, o))
            .Problem(409, "fiscal_number_used");
    }

    [Fact]
    public async Task AnNfceInContingencyRejectedKeepsItsKey()
    {
        await using var acbr = await FakeAcbr.Start();
        await using var api = await acbr.Api(fixture);
        var o = await api.SignUp("Loja A");
        await OpenCash(api, o);
        await NfeCompany(api, o);
        (await api.Put("/v1/fiscal/settings", new { nfce = new { enabled = true } }, o)).Expect(200);
        var pdv = Guid.CreateVersion7().ToString();
        (await api.Put($"/v1/fiscal/nfce-stations/{pdv}", new { name = "Caixa 1" }, o)).Expect(201);
        // The SEFAZ rejects the NCM
        var product = await FiscalProduct(api, o, "CABO", "19.90", "99999999");
        var sale = await CounterSale(api, o, product, "desktop", null);
        var issued = Second(DateTime.UtcNow.AddHours(-1));
        var key = ContingencyKey(o.CompanyId, issued, 2, 7, "87654321");
        var cont = new JsonObject
        {
            ["station"] = pdv, ["number"] = 7, ["code"] = "87654321", ["issuedAt"] = Rfc3339(issued), ["enteredAt"] = Rfc3339(issued),
            ["reason"] = "Sem conexão com a internet no caixa", ["accessKey"] = key,
            ["qrCode"] = $"https://www.homologacao.nfce.fazenda.sp.gov.br/qrcode?p={key}|3|2|01|44.80|||assinatura",
        };
        var issue = $"/v1/sales-orders/{sale}/nfce";
        Assert.Equal("rejected", (await api.Post(issue, new JsonObject { ["contingency"] = cont }, o)).Expect(202).S("status"));
        // Issued again (the registration fixed), the same number and key, as printed
        var doc = (await api.Post(issue, new { }, o)).Expect(202);
        Assert.Equal("7", doc.S("number"));
        Assert.Equal("2", doc.S("series"));
        Assert.Equal(key, doc.S("accessKey"));
        Assert.Equal("true", doc.S("contingency"));
        Assert.Equal("NFe" + key, acbr.Last.S("infNFe.Id"));
        Same("9", Json.At(acbr.Last, "infNFe.ide.tpEmis"));
    }

    [Fact]
    public async Task ANumberThePdvDiscardedIsInutilized()
    {
        await using var acbr = await FakeAcbr.Start();
        await using var api = await acbr.Api(fixture);
        var o = await api.SignUp("Loja A");
        await OpenCash(api, o);
        await NfeCompany(api, o);
        (await api.Put("/v1/fiscal/settings", new { nfce = new { enabled = true } }, o)).Expect(200);
        var pdv = Guid.CreateVersion7().ToString();
        (await api.Put($"/v1/fiscal/nfce-stations/{pdv}", new { name = "Caixa 1" }, o)).Expect(201);
        var discard = $"/v1/fiscal/nfce-stations/{pdv}/discards";
        (await api.Post(discard, new { environment = "teste", number = 3 }, o)).Invalid("environment");
        (await api.Post(discard, new { environment = "homologacao", number = 0 }, o)).Invalid("number");
        (await api.Post($"/v1/fiscal/nfce-stations/{Guid.CreateVersion7()}/discards", new { environment = "homologacao", number = 3 }, o))
            .Problem(404, "not_found");

        // The sale with the nota 3 was discarded on the PDV: the number is inutilized at once
        var created = await api.Post(discard, new { environment = "homologacao", number = 3 }, o);
        var ev = created.Expect(201);
        Assert.Equal("pending", ev.S("status"));
        Assert.EndsWith("/v1/fiscal-events/" + ev.S("id"), created.Header("Location"));
        Same(JsonSerializer.Serialize(new
        {
            ambiente = "homologacao", cnpj = o.CompanyId, ano = DateTime.UtcNow.AddHours(-3).Year % 100, serie = 2, numero_inicial = 3,
            numero_final = 3, justificativa = "NFC-e descartada no PDV Caixa 1 sem enviar a venda",
        }), acbr.Last);
        // Asked again (the answer lost): the same inutilização
        var again = (await api.Post(discard, new { environment = "homologacao", number = 3 }, o)).Expect(200);
        Assert.Equal(ev.S("id"), again.S("id"));
        await Poll(api, TimeSpan.FromMinutes(1));
        var list = (await api.Get("/v1/fiscal/inutilizations", o)).Expect(200);
        Assert.Equal(1, Count(list));
        Assert.Equal("registered", list.S("0.status"));
        Assert.Equal("nfce", list.S("0.model"));
        Assert.Equal("2", list.S("0.series"));
        // The PDV goes on after it
        Assert.Equal("4", (await api.Put($"/v1/fiscal/nfce-stations/{pdv}", new { name = "Caixa 1" }, o)).Expect(200).S("nextNumber"));

        // A number of a nota the API has (the sale arrived, the answer to the PDV was lost): kept
        var product = await FiscalProduct(api, o, "CABO", "19.90", "85444200");
        var sale = await CounterSale(api, o, product, "desktop", null);
        var issued = Second(DateTime.UtcNow.AddHours(-1));
        var key = ContingencyKey(o.CompanyId, issued, 2, 5, "12345678");
        (await api.Post($"/v1/sales-orders/{sale}/nfce", new JsonObject
        {
            ["contingency"] = new JsonObject
            {
                ["station"] = pdv, ["number"] = 5, ["code"] = "12345678", ["issuedAt"] = Rfc3339(issued), ["enteredAt"] = Rfc3339(issued),
                ["reason"] = "Sem conexão com a internet no caixa", ["accessKey"] = key,
                ["qrCode"] = $"https://www.homologacao.nfce.fazenda.sp.gov.br/qrcode?p={key}|3|2|01|19.90|||assinatura",
            },
        }, o)).Expect(202);
        (await api.Post(discard, new { environment = "homologacao", number = 5 }, o)).Problem(409, "fiscal_number_used");
        Assert.Equal(1, Count((await api.Get("/v1/fiscal/inutilizations", o)).Expect(200)));
        // Of another company: not found
        var b = await api.SignUp("Loja B");
        (await api.Post(discard, new { environment = "homologacao", number = 4 }, b)).Problem(404, "not_found");
    }
}
