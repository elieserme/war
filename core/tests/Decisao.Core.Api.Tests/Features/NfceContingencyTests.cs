using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Xml;
using Decisao.Core.Api.Tests.Infrastructure;
using static Decisao.Core.Api.Tests.Features.StoreCertificateTests;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class NfceContingencyTests(ApiFixture fixture)
{
    [Fact]
    public async Task SignedContingenciesSurviveLostResponsesAndOutOfOrderDelivery()
    {
        using var worker = new SigningWorker();
        await using var api = await fixture.Start(false, services =>
            services.AddHttpClient<FiscalWorkerClient>().ConfigurePrimaryHttpMessageHandler(() => worker),
            "FISCAL_A1_KEY", worker.Key, "FISCAL_A1_ROOTS_FILE", worker.Roots,
            "FISCAL_WORKER_URL", "http://localhost", "FISCAL_WORKER_SECRET", worker.Secret);
        var owner = await api.SignUp("Fiscal", Values.NumericCnpj());
        var store = (await api.Get("/v1/stores", owner)).Expect(200).S("0.id");
        var path = "/v1/fiscal/establishments/" + store;
        var endpoint = path + "/homologation/nfce/contingencies";
        var terminalId = Guid.CreateVersion7();
        var devicePath = "/v1/sync/devices/" + terminalId;
        (await api.Put(devicePath, new { platform = "windows", pending = 3 }, owner)).Expect(201);
        var issuer = new { cnpj = owner.CompanyId, state = "SP", municipality = "3550308", regime = "mei",
            revision = 0, stateRegistration = "123" };
        (await api.Put(path, issuer, owner)).Expect(200);
        var password = Guid.NewGuid().ToString();
        var bytes = worker.Issue(owner.CompanyId, password);
        using var cert = X509CertificateLoader.LoadPkcs12(bytes, password, X509KeyStorageFlags.EphemeralKeySet);
        (await api.Put("https://localhost" + path + "/certificate", Upload(bytes, password), owner)).Expect(200);
        var seriesId = (await api.Post(path + "/series",
            new { model = 65, series = 17, terminalId, environment = "homologation" }, owner)).Expect(201).S("id");
        var profile = path + "/series/" + seriesId + "/offline-profile";
        var unitId = (await api.Get("/v1/units?code=UN", owner)).Expect(200).S("0.id");
        var productId = await api.Create(owner, "/v1/products", new { sku = "CAF", name = "Cafe", unitId,
            salePrice = "10", ncm = "19059090", origin = 0 });
        var scenario = new { issuer.state, issuer.regime, destination = "SP", operation = "sale", recipient = "consumer",
            classification = "19059090", origin = 0 };
        var components = new[] { ("icms","102"), ("pis","07"), ("cofins","07") }.Select(x =>
            new { tax = x.Item1, code = x.Item2, rate = 0, reduction = 0, includeFreight = false });
        (await api.Post(path + "/tax/rules", new { scenario, components, validFrom = "2025-01-01",
            reference = "Teste", cfop = "5102" }, owner)).Expect(201);
        var cash = (await api.Get("/v1/payment-methods?kind=cash", owner)).Expect(200);
        (await api.Post("/v1/cash-sessions/open", new { storeId = store, financialAccountId = cash.S("0.financialAccountId"),
            openingAmount = "0" }, owner)).Expect(201);
        var issuedAt = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(-3));
        async Task<Guid> Sale()
        {
            var id = Guid.CreateVersion7();
            (await api.Post("/v1/sales-orders", new { id, storeId = store, channel = "desktop", complete = true,
                offlineAt = issuedAt.UtcDateTime, items = new[] { new { productId, quantity = "1" } },
                payments = new[] { new { paymentMethodId = cash.S("0.id"), amount = "10" } } }, owner)).Expect(201);
            return id;
        }
        var saleId = await Sale();
        var second = await Sale();
        var xml = Sign(cert, owner.CompanyId, issuedAt, 2);
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(xml)));
        var note = new { id = Guid.CreateVersion7(), saleId, seriesId, terminalId, revision = 1, number = 2,
            numericCode = "12345678", issuedAt, contingency = new { enteredAt = issuedAt, reason = "Sem conexao com o servidor" },
            issuerAddress = new { name = "Rua Teste", number = "1", district = "Centro", city = "Sao Paulo",
                issuer.municipality, zip = "01001000" }, signedXml = xml, digest = (string?)null };
        var other = await api.SignUp("Outra");
        var seller = await api.Member(owner, "seller");
        (await api.Post(endpoint, note, other)).Expect(404);
        (await api.Post(endpoint, note, seller)).Expect(403);
        (await api.Post(endpoint, note with { terminalId = Guid.CreateVersion7() }, owner)).Expect(404);
        (await api.Post(endpoint, note with { number = 0 }, owner)).Problem(422, "invalid_contingency");
        (await api.Post(endpoint, note with { revision = 2 }, owner)).Problem(409, "offline_source_mismatch");
        (await api.Post(endpoint, note with { digest = new string('0',64) }, owner)).Problem(409, "offline_archive_mismatch");
        var pos = xml.IndexOf("<SignatureValue>", StringComparison.Ordinal) + "<SignatureValue>".Length;
        var altered = xml[..pos] + (xml[pos] == 'A' ? "B" : "A") + xml[(pos + 1)..];
        (await api.Post(endpoint, note with { signedXml = altered }, owner)).Problem(409, "offline_archive_mismatch");
        (await api.Post(endpoint, note with { signedXml = xml.Replace("<vNF>10.00", "<vNF>11.00") }, owner))
            .Problem(409, "offline_archive_mismatch");
        Assert.Equal(0, worker.Checks);
        worker.Offline = true;
        (await api.Post(endpoint, note, owner)).Problem(503, "fiscal_worker_unavailable");
        worker.Offline = false;
        (await api.Post(endpoint, note, owner)).Problem(409, "certificate_untrusted");
        worker.Publish(bytes, password, false, omitRootList: true);
        (await api.Post(endpoint, note, owner)).Problem(409, "certificate_untrusted");
        worker.Publish(bytes, password, false, expired: true);
        (await api.Post(endpoint, note, owner)).Problem(409, "certificate_untrusted");
        worker.Publish(bytes, password, true);
        (await api.Post(endpoint, note, owner)).Problem(409, "certificate_untrusted");
        worker.Publish(bytes, password, false, revokeIssuer: true);
        (await api.Post(endpoint, note, owner)).Problem(409, "certificate_untrusted");
        (await api.Get(path + "/homologation/dispatches/" + note.id, owner)).Expect(404);
        worker.Publish(bytes, password, false);
        Assert.Equal("0", (await api.Get(profile, owner)).Expect(200).S("lastNumber"));
        var replies = await Task.WhenAll(api.Post(endpoint, note, owner), api.Post(endpoint, note with { digest = digest }, owner));
        foreach (var reply in replies) reply.Expect(reply.Status == 200 ? 200 : 201);
        Assert.Single(replies, x => x.Status == 201);
        Assert.Single(replies, x => x.Status == 200);
        var checks = worker.Checks;
        worker.Offline = true;
        (await api.Post(endpoint, note, owner)).Expect(200);
        Assert.Equal(checks, worker.Checks);
        worker.Offline = false;
        // The offline clients poll immediately after acceptance. No additional POST is needed.
        var dispatch = path + "/homologation/dispatches/" + note.id;
        var queued = (await api.Get(dispatch, owner)).Expect(200);
        Assert.Equal(queued.ToJsonString(), (await api.Post(dispatch, new { }, owner)).Expect(200).ToJsonString());
        (await api.Get(dispatch, other)).Expect(404);
        (await api.Get(dispatch, seller)).Problem(403, "forbidden");
        Assert.Equal("pending", queued.S("status"));
        Assert.Equal("SP65", queued.S("authorizer"));
        Assert.Equal(note.id.ToString(), queued.S("documentId"));
        Assert.Contains("Id=\"NFe" + queued.S("accessKey") + "\"", xml);
        Assert.Equal(1L, await api.Scalar<long>("""
            select count(*) from nfce_dispatch where tenant_id = public.core_tenant($1)
              and company_uuid = public.core_company($1) and document_id = $2 and digest = $3 and attempts = 0
            """, owner.CompanyId, note.id, digest));
        var issues = (await api.Get(path + "/homologation/nfce/issues", owner)).Expect(200);
        Assert.Empty(issues["items"]!.AsArray());
        foreach (var reply in replies)
        {
            var result = reply.Expect(reply.Status);
            Assert.Equal(note.id.ToString(), result.S("id"));
            Assert.Equal(note.saleId.ToString(), result.S("saleId"));
            Assert.Equal(digest, result.S("digest"));
            Assert.Equal("validated", result.S("status"));
        }
        (await api.Post(endpoint, note with { number = 1 }, owner)).Problem(409, "offline_archive_mismatch");
        (await api.Post(endpoint, note with { id = Guid.CreateVersion7() }, owner)).Problem(409, "source_already_linked");
        var gaps = path + "/series/" + seriesId + "/gaps";
        var waiting = (await api.Get(gaps, owner)).Expect(200);
        Assert.Equal(terminalId.ToString(), waiting.S("terminalId"));
        Assert.Equal("2", waiting.S("lastNumber"));
        var gap = Assert.Single(waiting["items"]!.AsArray())!;
        Assert.Equal("1", gap.S("number"));
        Assert.Equal("awaiting_terminal", gap.S("status"));
        Assert.Null(gap["documentId"]);
        Assert.Null(gap["year"]);
        Assert.Null(gap["invalidationId"]);
        Assert.Null(waiting["next"]);
        var earlier = note with { id = Guid.CreateVersion7(), saleId = second };
        (await api.Post(endpoint, earlier, owner)).Problem(409, "offline_number_conflict");
        (await api.Post(endpoint, earlier with { number = 1, signedXml = Sign(cert, owner.CompanyId, issuedAt, 1) }, owner)).Expect(201);
        Assert.Equal("2", (await api.Get(profile, owner)).Expect(200).S("lastNumber"));
        Assert.Empty((await api.Get(gaps, owner)).Expect(200)["items"]!.AsArray());
        var distant = note with { id = Guid.CreateVersion7(), saleId = await Sale(), number = 1003,
            signedXml = Sign(cert, owner.CompanyId, issuedAt, 1003) };
        (await api.Post(endpoint, distant, owner)).Expect(201);
        var first = (await api.Get(gaps + "?after=0", owner)).Expect(200);
        Assert.Equal(998, first["items"]!.AsArray().Count);
        Assert.Equal("3", first.S("items.0.number"));
        Assert.Equal("1000", first.S("items.997.number"));
        Assert.Equal(1000, first["next"]!.GetValue<int>());
        var last = (await api.Get(gaps + "?after=1000", owner)).Expect(200);
        Assert.Equal(2, last["items"]!.AsArray().Count);
        Assert.Equal("1001", last.S("items.0.number"));
        Assert.Equal("1002", last.S("items.1.number"));
        Assert.Null(last["next"]);
        Assert.Empty((await api.Get(gaps + "?after=1003", owner)).Expect(200)["items"]!.AsArray());
        Assert.Equal("1003", (await api.Get(profile, owner)).Expect(200).S("lastNumber"));
        (await api.Put(path, issuer with { revision = 1 }, owner)).Expect(200);
        (await api.Post(endpoint, note, owner)).Expect(200);
        Assert.Equal(1L, await api.Scalar<long>("""
            select count(*) from audit_logs where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1)
                and entity_name = 'NfceContingency' and entity_id = $2 and not (new_values ? 'body')
            """, owner.CompanyId, note.id.ToString()));
        Assert.Equal(1L, await api.Scalar<long>("""
            select count(*) from audit_record where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1)
                and entity_type = 'NfceContingency' and entity_id = $2
            """, owner.CompanyId, note.id));
        Assert.Equal("3", (await api.Get(devicePath, owner)).Expect(200).S("pending"));
        (await api.Delete(devicePath, owner)).Expect(204);
        Assert.Equal(last.ToJsonString(), (await api.Get(gaps + "?after=1000", owner)).Expect(200).ToJsonString());
        (await api.Post(endpoint, note, owner)).Problem(401, "device_revoked");

        var docs = path + "/simulation/documents";
        var central = (await api.Post(path + "/series",
            new { model = 65, series = 18, environment = "homologation" }, owner)).Expect(201).S("id");
        (await api.Post(docs, new { id = Guid.CreateVersion7(), saleId, model = "65", seriesId = central,
            destination = "SP", recipient = "consumer", nfe = new { note.issuerAddress } }, owner))
            .Problem(409, "source_already_linked");
        var download = docs + "/" + note.id + "/xml";
        (await api.Get(docs, other)).Expect(404);
        (await api.Get(download, other)).Expect(404);
        (await api.Get(docs, seller)).Expect(403);
        (await api.Get(download, seller)).Expect(403);
        var listing = await api.Get(docs, owner);
        Assert.Equal("no-store", listing.Header("Cache-Control"));
        var items = listing.Expect(200).AsArray();
        Assert.Equal(3, items.Count);
        Assert.Equal(listing.Text, (await api.Get(docs + "?status=validated", owner)).Text);
        Assert.Empty((await api.Get(docs + "?status=authorized", owner)).Expect(200).AsArray());
        var item = Assert.Single(items, x => x.S("id") == note.id.ToString())!;
        Assert.Equal("65", item.S("model"));
        Assert.Equal("validated", item.S("status"));
        Assert.Equal("1", item.S("revision"));
        Assert.Equal("true", item.S("simulation"));
        Assert.Null(item["protocol"]);
        Assert.Equal(seriesId, item.S("seriesId"));
        Assert.Equal("17", item.S("series"));
        Assert.Equal("2", item.S("number"));
        Assert.Equal(saleId.ToString(), item.S("saleId"));
        Assert.Equal(digest, item.S("digest"));
        Assert.Equal(issuedAt.ToUnixTimeMilliseconds(), item["createdAt"]!.GetValue<DateTimeOffset>().ToUnixTimeMilliseconds());
        Assert.DoesNotContain("signedXml", listing.Text);
        var file = await api.Get(download, owner);
        Assert.Equal(200, file.Status);
        Assert.Equal("no-store", file.Header("Cache-Control"));
        Assert.StartsWith("application/xml", file.ContentType);
        Assert.Equal(xml, file.Text);
        var receiptPath = dispatch + "/receipt";
        await api.Scalar<int>("""
            update nfce_dispatch set status = 'authorized', protocol = '12345678901234567', checked_at = now()
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and document_id = $2
            """, owner.CompanyId, note.id);
        (await api.Get(receiptPath, other)).Expect(404);
        (await api.Get(receiptPath, seller)).Problem(403, "forbidden");
        var receipt = (await api.Get(receiptPath, owner)).Expect(200);
        Assert.Equal(note.id.ToString(), receipt.S("id"));
        Assert.Equal(saleId.ToString(), receipt.S("saleId"));
        Assert.Equal("12345678901234567", receipt.S("protocol"));
        Assert.Equal(digest, receipt.S("digest"));
        Assert.Equal(xml, receipt.S("signedXml"));
        var context = new DefaultHttpContext { RequestServices = api.Services };
        context.Request.Headers.Authorization = "Bearer " + owner.AccessToken;
        var caller = await AuthHelpers.AuthenticateAsync(context);
        var keys = ActivatorUtilities.CreateInstance<FiscalKeyRehearsal>(api.Services);
        var original = worker.Key;
        var next = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        Task<int> Rotate(string from, string to) =>
            keys.RunAsync(caller, Guid.Parse(store), from, to, CancellationToken.None);
        Assert.Equal(4, await Rotate(original, next));
        (await api.Get(download, owner)).Problem(409, "archive_mismatch");
        await using var recovered = await fixture.Start("FISCAL_A1_KEY", next, "FISCAL_A1_ROOTS_FILE", worker.Roots);
        Assert.Equal(xml, (await recovered.Get(receiptPath, owner)).Expect(200).S("signedXml"));
        Assert.Equal(4, await Rotate(next, original));
        Assert.Equal(xml, (await api.Get(download, owner)).Text);
        const string certificateSql = """
            select body from store_certificate where tenant_id = $1 and company_uuid = $2 and id = $3
            """;
        var before = await api.Scalar<byte[]>(certificateSql, caller.TenantId, caller.CompanyUuid, Guid.Parse(store));
        await api.Scalar<int>("""
            update nfce_contingency set body = set_byte(body, 0, get_byte(body, 0) # 1)
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2
            """, owner.CompanyId, note.id);
        (await api.Get(download, owner)).Problem(409, "archive_mismatch");
        (await api.Get(receiptPath, owner)).Problem(409, "archive_mismatch");
        await Assert.ThrowsAsync<ProblemException>(() => Rotate(original, next));
        Assert.Equal(before, await api.Scalar<byte[]>(certificateSql, caller.TenantId, caller.CompanyUuid, Guid.Parse(store)));
        Assert.Equal(8L, await api.Scalar<long>("""
            select count(*) from audit_record where tenant_id = $1 and company_uuid = $2
              and data = '{"keyRotated":true}'::jsonb
            """, caller.TenantId, caller.CompanyUuid));
    }

    // Independent XMLDSig implementation for an isolated, synthetic cash sale.
    private static string Sign(X509Certificate2 cert, string cnpj, DateTimeOffset at, int number)
    {
        using var rsa = cert.GetRSAPrivateKey()!;
        var time = at.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
        var prefix = FormattableString.Invariant($"35{at:yyMM}{cnpj}65017{number:000000000}912345678");
        var remainder = prefix.Reverse().Select((c, i) => (c - '0') * (2 + i % 8)).Sum() % 11;
        var access = prefix + (remainder < 2 ? 0 : 11 - remainder);
        var data = FormattableString.Invariant($"{access}|3|2|{at:dd}|10.00||");
        var qr = data + "|" + Convert.ToBase64String(rsa.SignData(Encoding.UTF8.GetBytes(data),
            HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1));
        const string portal = "https://www.homologacao.nfce.fazenda.sp.gov.br/";
        var doc = new XmlDocument { XmlResolver = null };
        doc.LoadXml($"""
            <NFe xmlns="http://www.portalfiscal.inf.br/nfe"><infNFe versao="4.00" Id="NFe{access}">
            <ide><cUF>35</cUF><cNF>12345678</cNF><natOp>VENDA</natOp><mod>65</mod><serie>17</serie><nNF>{number}</nNF>
            <dhEmi>{time}</dhEmi><tpNF>1</tpNF><idDest>1</idDest><cMunFG>3550308</cMunFG><tpImp>4</tpImp><tpEmis>9</tpEmis>
            <cDV>{access[^1]}</cDV><tpAmb>2</tpAmb><finNFe>1</finNFe><indFinal>1</indFinal><indPres>1</indPres>
            <procEmi>0</procEmi><verProc>Decisao-1</verProc><dhCont>{time}</dhCont><xJust>Sem conexao com o servidor</xJust></ide>
            <emit><CNPJ>{cnpj}</CNPJ><xNome>Fiscal LTDA</xNome><enderEmit><xLgr>Rua Teste</xLgr><nro>1</nro>
            <xBairro>Centro</xBairro><cMun>3550308</cMun><xMun>Sao Paulo</xMun><UF>SP</UF><CEP>01001000</CEP>
            <cPais>1058</cPais><xPais>BRASIL</xPais></enderEmit><IE>123</IE><CRT>4</CRT></emit>
            <det nItem="1"><prod><cProd>CAF</cProd><cEAN>SEM GTIN</cEAN>
            <xProd>NOTA FISCAL EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL</xProd><NCM>19059090</NCM>
            <CFOP>5102</CFOP><uCom>UN</uCom><qCom>1.0000</qCom><vUnCom>10.0000</vUnCom><vProd>10.00</vProd>
            <cEANTrib>SEM GTIN</cEANTrib><uTrib>UN</uTrib><qTrib>1.0000</qTrib><vUnTrib>10.0000</vUnTrib><indTot>1</indTot></prod>
            <imposto><ICMS><ICMSSN102><orig>0</orig><CSOSN>102</CSOSN></ICMSSN102></ICMS>
            <PIS><PISNT><CST>07</CST></PISNT></PIS><COFINS><COFINSNT><CST>07</CST></COFINSNT></COFINS></imposto></det>
            <total><ICMSTot><vBC>0.00</vBC><vICMS>0.00</vICMS><vICMSDeson>0.00</vICMSDeson><vFCP>0.00</vFCP>
            <vBCST>0.00</vBCST><vST>0.00</vST><vFCPST>0.00</vFCPST><vFCPSTRet>0.00</vFCPSTRet>
            <vProd>10.00</vProd><vFrete>0.00</vFrete><vSeg>0.00</vSeg><vDesc>0.00</vDesc><vII>0.00</vII><vIPI>0.00</vIPI>
            <vIPIDevol>0.00</vIPIDevol><vPIS>0.00</vPIS><vCOFINS>0.00</vCOFINS><vOutro>0.00</vOutro><vNF>10.00</vNF>
            </ICMSTot></total><transp><modFrete>9</modFrete></transp><pag><detPag><indPag>0</indPag><tPag>01</tPag>
            <vPag>10.00</vPag></detPag></pag></infNFe><infNFeSupl><qrCode>{portal}qrcode?p={qr}</qrCode>
            <urlChave>{portal}consulta</urlChave></infNFeSupl></NFe>
            """);
        var signer = new SignedXml(doc) { SigningKey = rsa };
        signer.SignedInfo!.SignatureMethod = SignedXml.XmlDsigRSASHA1Url;
        var reference = new Reference("#NFe" + access) { DigestMethod = SignedXml.XmlDsigSHA1Url };
        reference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
        reference.AddTransform(new XmlDsigC14NTransform());
        signer.AddReference(reference);
        signer.KeyInfo.AddClause(new KeyInfoX509Data(cert));
        signer.ComputeSignature();
        doc.DocumentElement!.AppendChild(doc.ImportNode(signer.GetXml(), true));
        return doc.OuterXml;
    }
}
