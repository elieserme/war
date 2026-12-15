using Decisao.Api.Features.Fiscal;
using Decisao.Api.Tests.Infrastructure;

namespace Decisao.Api.Tests.Features;

/// <summary>
/// The import of the NF-e of the supplier into a receipt (04 §7): the XML, or its key through the
/// distribution of the DF-e of the ACBr API
/// </summary>
[Collection("api")]
public sealed class NfeImportTests(ApiFixture fixture)
{
    private static readonly byte[] Pfx = [0x30, 0x82, 0x0a, 0x01, 0x02, 0x03];

    private TestApi Api => fixture.Api;

    private static string NumericCnpj() =>
        Decisao.Api.Common.Validation.Cnpj.WithDigits(Random.Shared.NextInt64(100_000_000_000, 999_999_999_999).ToString());

    /// <summary>A key of the NF-e with its check digit</summary>
    private static string AccessKey(string cnpj, int number)
    {
        var stem = $"352612{cnpj}55001{number:D9}1{number:D8}";
        int sum = 0, weight = 2;
        for (var i = stem.Length - 1; i >= 0; i--)
        {
            sum += (stem[i] - '0') * weight;
            if (++weight > 9)
            {
                weight = 2;
            }
        }
        var digit = 11 - sum % 11;
        return stem + (digit >= 10 ? 0 : digit);
    }

    /// <summary>
    /// An authorized NF-e of the supplier to the company: 10 × 2.50 with 1.00 off (a GTIN) and 2 ×
    /// 15.00 (no GTIN), freight 5.00 and IPI 3.00 → 62.00
    /// </summary>
    private static string SupplierNote(string key, string supplier, string recipient) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <nfeProc xmlns="http://www.portalfiscal.inf.br/nfe" versao="4.00"><NFe><infNFe Id="NFe{key}" versao="4.00">
        <ide><cUF>35</cUF><mod>55</mod><serie>1</serie><nNF>1234</nNF><dhEmi>2026-12-10T09:30:00-03:00</dhEmi><tpNF>1</tpNF></ide>
        <emit><CNPJ>{supplier}</CNPJ><xNome>Distribuidora Boa Ltda</xNome><xFant>Boa</xFant>
        <enderEmit><xLgr>Rua das Flores</xLgr><nro>100</nro><xBairro>Centro</xBairro><cMun>3550308</cMun><xMun>São Paulo</xMun>
        <UF>SP</UF><CEP>01001000</CEP><fone>1133334444</fone></enderEmit><IE>110042490114</IE><CRT>3</CRT></emit>
        <dest><CNPJ>{recipient}</CNPJ><xNome>Loja A</xNome></dest>
        <det nItem="1"><prod><cProd>AB-01</cProd><cEAN>7894900011517</cEAN><xProd>Refrigerante Lata 350ml</xProd><NCM>22021000</NCM>
        <CEST>0300700</CEST><CFOP>5102</CFOP><uCom>UN</uCom><qCom>10.0000</qCom><vUnCom>2.5000000000</vUnCom><vProd>25.00</vProd>
        <cEANTrib>7894900011517</cEANTrib><uTrib>UN</uTrib><qTrib>10.0000</qTrib><vUnTrib>2.5000000000</vUnTrib><vDesc>1.00</vDesc><indTot>1</indTot></prod></det>
        <det nItem="2"><prod><cProd>XY-99</cProd><cEAN>SEM GTIN</cEAN><xProd>Copo Descartável 200ml CX</xProd><NCM>39241000</NCM>
        <CFOP>5102</CFOP><uCom>CX</uCom><qCom>2.0000</qCom><vUnCom>15.0000000000</vUnCom><vProd>30.00</vProd>
        <cEANTrib>SEM GTIN</cEANTrib><uTrib>CX</uTrib><qTrib>2.0000</qTrib><vUnTrib>15.0000000000</vUnTrib><indTot>1</indTot></prod></det>
        <total><ICMSTot><vBC>0.00</vBC><vICMS>0.00</vICMS><vProd>55.00</vProd><vFrete>5.00</vFrete><vSeg>0.00</vSeg><vDesc>1.00</vDesc>
        <vIPI>3.00</vIPI><vOutro>0.00</vOutro><vNF>62.00</vNF></ICMSTot></total></infNFe></NFe>
        <protNFe versao="4.00"><infProt><chNFe>{key}</chNFe><cStat>100</cStat><xMotivo>Autorizado o uso da NF-e</xMotivo></infProt></protNFe></nfeProc>
        """;

    private static async Task<string> Unit(TestApi api, Session o, string code) => (await api.Get("/v1/units?code=" + code, o)).Expect(200)[0].S("id");

    [Fact]
    public async Task TheNoteOfTheSupplierBecomesAReceipt()
    {
        var o = await Api.SignUp("Loja A");
        var cnpj = NumericCnpj();
        var key = AccessKey(cnpj, 1234);
        var xml = SupplierNote(key, cnpj, o.CompanyId);
        var soda = await Api.Create(o, "/v1/products", new
        {
            sku = "REFRI", name = "Refrigerante", barcode = "7894900011517", unitId = await Unit(Api, o, "UN"), salePrice = "5",
        });
        // The preview: the supplier is new, the soda is found by its barcode, the cups are not
        var p = (await Api.Post("/v1/purchase-receipts/parse-nfe-xml", new { xml }, o)).Expect(200);
        Assert.Equal(key, p.S("key"));
        Assert.Equal("1234", p.S("number"));
        Assert.Equal("2026-12-10", p.S("issueDate"));
        Assert.Equal("true", p.S("forThisCompany"));
        Assert.Equal("null", p.S("supplier.partnerId"));
        Assert.Equal("Distribuidora Boa Ltda", p.S("supplier.name"));
        Assert.Equal("5.00", p.S("freightAmount"));
        Assert.Equal("3.00", p.S("otherCosts"));
        Assert.Equal("62.00", p.S("total"));
        Assert.Equal(soda, p.S("items.0.product.id"));
        Assert.Equal("barcode", p.S("items.0.match"));
        Assert.Equal("2.5000", p.S("items.0.unitCost"));
        Assert.Equal("1.00", p.S("items.0.discountAmount"));
        Assert.Equal("null", p.S("items.1.product"));
        Assert.Equal("null", p.S("items.1.barcode"));
        Assert.Equal("XY-99", p.S("items.1.code"));
        Assert.Equal("CX", p.S("items.1.unit"));
        Assert.Equal("null", p.S("receipt"));
        // Every item needs a product
        var warehouse = (await Api.Get("/v1/warehouses", o)).Expect(200)[0].S("id");
        (await Api.Post("/v1/purchase-receipts/import-nfe", new { xml, warehouseId = warehouse, items = new[] { new { number = 1, productId = soda } } },
            o)).Invalid("items");
        (await Api.Post("/v1/purchase-receipts/import-nfe", new
        {
            xml, warehouseId = warehouse, items = new object[] { new { number = 1, productId = soda }, new { number = 2 } },
        }, o)).Invalid("items[1].productId");
        // The cups are bought by the box of 50: 100 units at 0.30
        var reply = await Api.Post("/v1/purchase-receipts/import-nfe", new
        {
            xml, warehouseId = warehouse, items = new object[]
            {
                new { number = 1, productId = soda, newSalePrice = "5.50" },
                new { number = 2, newProduct = new { name = "Copo 200ml", unitId = await Unit(Api, o, "UN"), salePrice = "0.50" }, quantity = "100" },
            },
        }, o);
        var receipt = reply.Expect(201);
        Assert.Contains("/v1/purchase-receipts/" + receipt.S("id"), reply.Header("Location"));
        Assert.Equal("draft", receipt.S("status"));
        Assert.Equal(key, receipt.S("invoiceKey"));
        Assert.Equal("1234", receipt.S("invoiceNumber"));
        Assert.Equal("1", receipt.S("invoiceSeries"));
        Assert.Equal("2026-12-10", receipt.S("invoiceDate"));
        Assert.Equal("62.00", receipt.S("total"));
        Assert.Equal("Refrigerante Lata 350ml", receipt.S("items.0.description"));
        Assert.Equal("24.00", receipt.S("items.0.total"));
        Assert.Equal("true", receipt.S("items.0.updateSalePrice"));
        Assert.Equal("100.0000", receipt.S("items.1.quantity"));
        Assert.Equal("0.3000", receipt.S("items.1.unitCost"));
        // The supplier and the product made from the note
        var supplierId = receipt.S("supplierId");
        var partner = (await Api.Get("/v1/partners/" + supplierId, o)).Expect(200);
        Assert.Equal(cnpj, partner.S("document"));
        Assert.Equal("true", partner.S("isSupplier"));
        Assert.Equal("São Paulo", partner.S("addresses.0.city"));
        var cup = (await Api.Get("/v1/products/" + receipt.S("items.1.productId"), o)).Expect(200);
        Assert.Equal("XY-99", cup.S("sku"));
        Assert.Equal("Copo 200ml", cup.S("name"));
        Assert.Equal("39241000", cup.S("ncm"));
        Assert.Equal("0.50", cup.S("salePrice"));
        // The same note again: already received
        var both = new[] { new { number = 1, productId = soda }, new { number = 2, productId = soda } };
        (await Api.Post("/v1/purchase-receipts/import-nfe", new { xml, warehouseId = warehouse, items = both }, o))
            .Problem(409, "nfe_already_received");
        // The next note of the supplier finds both: the cups by the description of the last receipt
        var again = (await Api.Post("/v1/purchase-receipts/parse-nfe-xml", new { xml }, o)).Expect(200);
        Assert.Equal(supplierId, again.S("supplier.partnerId"));
        Assert.Equal(receipt.S("id"), again.S("receipt.id"));
        Assert.Equal(cup.S("id"), again.S("items.1.product.id"));
        Assert.Equal("history", again.S("items.1.match"));
        // A note of another company is told; what is not an NF-e is refused
        var other = (await Api.Post("/v1/purchase-receipts/parse-nfe-xml", new { xml = SupplierNote(key, cnpj, NumericCnpj()) }, o)).Expect(200);
        Assert.Equal("false", other.S("forThisCompany"));
        (await Api.Post("/v1/purchase-receipts/parse-nfe-xml", new { xml = "<nota/>" }, o)).Invalid("xml");
        (await Api.Post("/v1/purchase-receipts/parse-nfe-xml", new { xml = "não é xml" }, o)).Invalid("xml");
        (await Api.Post("/v1/purchase-receipts/parse-nfe-xml", new { xml = "<a><b></a>" }, o)).Invalid("xml");
        (await Api.Post("/v1/purchase-receipts/parse-nfe-xml", new { xml = xml.Replace("<cStat>100", "<cStat>101") }, o)).Invalid("xml");
        // The seller does not receive; the stock keeper does, but registers no supplier
        (await Api.Post("/v1/purchase-receipts/parse-nfe-xml", new { xml }, await Api.Member(o, "seller"))).Expect(403);
        var keeper = await Api.Member(o, "stock_keeper");
        var otherKey = AccessKey(cnpj, 1235);
        (await Api.Post("/v1/purchase-receipts/import-nfe", new
        {
            xml = SupplierNote(otherKey, NumericCnpj(), o.CompanyId), warehouseId = warehouse, items = both,
        }, keeper)).Expect(403);
        (await Api.Post("/v1/purchase-receipts/import-nfe", new
        {
            xml = SupplierNote(otherKey, cnpj, o.CompanyId), warehouseId = warehouse, items = both,
        }, keeper)).Expect(201);
    }

    [Fact]
    public async Task TheNoteIsFetchedByItsKey()
    {
        FiscalService.DistributionPoll = TimeSpan.FromMilliseconds(10);
        await using var acbr = await FakeAcbr.Start();
        await using var api = await acbr.Api(fixture);
        var o = await api.SignUp("Loja A");
        var cnpj = NumericCnpj();
        var key = AccessKey(cnpj, 77);
        // A key that is not one, and no certificate yet
        (await api.Post("/v1/purchase-receipts/nfe-by-key", new { key = "123" }, o)).Invalid("key");
        (await api.Post("/v1/purchase-receipts/nfe-by-key", new { key = key[..43] + (key[43] - '0' + 1) % 10 }, o)).Invalid("key");
        (await api.Post("/v1/purchase-receipts/nfe-by-key", new { key }, o)).Problem(422, "fiscal_not_ready");
        (await api.Put("/v1/companies/current", new
        {
            legalName = "Loja A Ltda", tradeName = "Loja A", taxRegime = "simples_nacional", stateRegistration = "110042490114",
            municipalRegistration = "12345", email = "fiscal@loja.com.br", phone = "(11) 99999-0000", zipCode = "01001000",
            street = "Praça da Sé", number = "1", district = "Sé", city = "São Paulo", cityIbgeCode = "3550308", state = "SP",
        }, o)).Expect(200);
        (await api.Put("/v1/fiscal/certificate", Uploads.Form(Pfx, "a1.pfx", "application/x-pkcs12", "password", "senha"), o)).Expect(200);
        // The SEFAZ has nothing
        (await api.Post("/v1/purchase-receipts/nfe-by-key", new { key }, o)).Problem(422, "nfe_not_found");
        // Only the summary: the ciência is registered, the XML comes after
        acbr.Issued(key, SupplierNote(key, cnpj, o.CompanyId));
        (await api.Post("/v1/purchase-receipts/nfe-by-key", new { key }, o)).Problem(409, "nfe_awaiting_manifest");
        var p = (await api.Post("/v1/purchase-receipts/nfe-by-key", new { key = "3526 " + key[4..] }, o)).Expect(200);
        Assert.Equal(key, p.S("key"));
        Assert.Equal("62.00", p.S("total"));
        Assert.Contains("<infNFe", p.S("xml"));
    }
}
