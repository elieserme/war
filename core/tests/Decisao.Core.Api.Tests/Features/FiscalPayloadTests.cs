using System.Xml.Linq;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Tests.Features;

public sealed class FiscalPayloadTests
{
    [Fact]
    public void InvalidCertificatePreservesTheFieldError()
    {
        var error = Assert.Throws<ProblemException>(() => CompanyCertificateInspector.Inspect([1, 2, 3], string.Empty));
        Assert.Equal(422, error.Status);
        Assert.Equal("validation_error", error.Code);
        Assert.True(error.FieldErrors!.ContainsKey("certificate"));
    }

    [Theory]
    [InlineData(55, 2, "2512", "2025-12-31T23:00:00-03:00")]
    [InlineData(55, 3, "2601", "2026-01-01T00:00:00-03:00")]
    [InlineData(65, 2, "2512", "2025-12-31T23:00:00-03:00")]
    [InlineData(65, 3, "2601", "2026-01-01T00:00:00-03:00")]
    public void EnvelopeMatchesReservedKey(int model, int utcHour, string yearMonth, string issuedAt)
    {
        Assert.Equal(35, IbgeStateCode.ForEmission("sp"));
        Assert.Equal(33, IbgeStateCode.ForEmission("RJ"));

        var ctx = new NfeBuildContext(
            Model: model,
            Production: false,
            Series: 1,
            Number: 42,
            IssuedAt: new DateTimeOffset(2026, 1, 1, utcHour, 0, 0, TimeSpan.Zero),
            OperationNature: "Venda de mercadoria",
            CfopInternal: "5102",
            CfopInterstate: "6102",
            TaxRegime: "simples_nacional",
            EmitterCnpj: "11222333000181",
            EmitterLegalName: "Decisao Teste LTDA",
            EmitterIe: "123456789",
            EmitterStreet: "Av Paulista",
            EmitterNumber: "1000",
            EmitterDistrict: "Bela Vista",
            EmitterCity: "Sao Paulo",
            EmitterCityIbge: "3550308",
            EmitterState: "SP",
            EmitterZip: "01310100",
            CustomerDocument: "52998224725",
            CustomerName: "Cliente Teste",
            CustomerState: "SP",
            TotalAmount: 199.90m,
            AdditionalInfo: "Pedido PV-000042",
            Items:
            [
                new NfeItemBuildData("SKU-1", "Mouse Optico", "84716053", "5102", "UN", 2m, 99.95m, 0m, 0, "102")
            ]);

        var (key, xml) = NfeXml.BuildEnvelope(ctx);

        Assert.Equal(44, key.Length);
        Assert.Equal(model.ToString(), key.Substring(20, 2));
        Assert.All(key, c => Assert.True(char.IsDigit(c)));
        Assert.Equal(NfeAccessKey.CheckDigit(key[..43]), key[^1] - '0');

        var doc = XDocument.Parse(xml);
        XNamespace ns = "http://www.portalfiscal.inf.br/nfe";
        Assert.Equal(ns + "enviNFe", doc.Root?.Name);
        var infNFe = doc.Root?.Element(ns + "NFe")?.Element(ns + "infNFe");
        Assert.NotNull(infNFe);
        Assert.Equal($"NFe{key}", infNFe!.Attribute("Id")?.Value);
        var ide = infNFe.Element(ns + "ide")!;
        Assert.Equal(yearMonth, key.Substring(2, 4));
        Assert.Equal(issuedAt, ide.Element(ns + "dhEmi")?.Value);
        Assert.Equal("2", ide.Element(ns + "tpAmb")?.Value);
        Assert.Equal(key[..2], ide.Element(ns + "cUF")?.Value);
        Assert.Equal(key.Substring(20, 2), ide.Element(ns + "mod")?.Value);
        Assert.Equal(key.Substring(35, 8), ide.Element(ns + "cNF")?.Value);
        Assert.Equal(key[43..], ide.Element(ns + "cDV")?.Value);
        Assert.Equal("199.90", infNFe.Element(ns + "total")?.Element(ns + "ICMSTot")?.Element(ns + "vNF")?.Value);
    }
}
