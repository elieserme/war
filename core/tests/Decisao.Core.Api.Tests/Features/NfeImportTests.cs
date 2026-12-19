using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>Import of supplier NF-e XML into a purchase receipt.</summary>
[Collection("api")]
public sealed class NfeImportTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    private static string NumericCnpj()
    {
        var stem = Random.Shared.NextInt64(100_000_000_000, 999_999_999_999).ToString();
        static int CheckDigit(string s, int[] w)
        {
            var sum = 0;
            for (var i = 0; i < w.Length; i++) sum += (s[i] - '0') * w[i];
            var rem = sum % 11;
            return rem < 2 ? 0 : 11 - rem;
        }
        var d1 = CheckDigit(stem, [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2]);
        var d2 = CheckDigit(stem + d1, [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2]);
        return stem + d1 + d2;
    }

    private static string AccessKey(string cnpj, int number)
    {
        var stem = $"352612{cnpj}55001{number:D9}1{number:D8}";
        int sum = 0, weight = 2;
        for (var i = stem.Length - 1; i >= 0; i--)
        {
            sum += (stem[i] - '0') * weight;
            if (++weight > 9) weight = 2;
        }
        var digit = 11 - sum % 11;
        return stem + (digit >= 10 ? 0 : digit);
    }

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

    private static async Task<string> Unit(TestApi api, Session o, string code) =>
        (await api.Get("/v1/units?code=" + code, o)).Expect(200)[0].S("id");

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
        var warehouse = (await Api.Get("/v1/warehouses", o)).Expect(200)[0].S("id");
        (await Api.Post("/v1/purchase-receipts/import-nfe", new { xml, warehouseId = warehouse, items = new[] { new { number = 1, productId = soda } } }, o))
            .Invalid("items");
        (await Api.Post("/v1/purchase-receipts/import-nfe", new
        {
            xml, warehouseId = warehouse, items = new object[] { new { number = 1, productId = soda }, new { number = 2 } },
        }, o)).Invalid("items[1].productId");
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
        var both = new[] { new { number = 1, productId = soda }, new { number = 2, productId = soda } };
        (await Api.Post("/v1/purchase-receipts/import-nfe", new { xml, warehouseId = warehouse, items = both }, o))
            .Problem(409, "nfe_already_received");
        var again = (await Api.Post("/v1/purchase-receipts/parse-nfe-xml", new { xml }, o)).Expect(200);
        Assert.Equal(supplierId, again.S("supplier.partnerId"));
        Assert.Equal(receipt.S("id"), again.S("receipt.id"));
        Assert.Equal(cup.S("id"), again.S("items.1.product.id"));
        Assert.Equal("history", again.S("items.1.match"));
        var other = (await Api.Post("/v1/purchase-receipts/parse-nfe-xml", new { xml = SupplierNote(key, cnpj, NumericCnpj()) }, o)).Expect(200);
        Assert.Equal("false", other.S("forThisCompany"));
        (await Api.Post("/v1/purchase-receipts/parse-nfe-xml", new { xml = "<nota/>" }, o)).Invalid("xml");
        (await Api.Post("/v1/purchase-receipts/parse-nfe-xml", new { xml = "não é xml" }, o)).Invalid("xml");
        (await Api.Post("/v1/purchase-receipts/parse-nfe-xml", new { xml = "<a><b></a>" }, o)).Invalid("xml");
        (await Api.Post("/v1/purchase-receipts/parse-nfe-xml", new { xml = xml.Replace("<cStat>100", "<cStat>101") }, o)).Invalid("xml");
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
}
