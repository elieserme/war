using Decisao.Domain.Fiscal;
using Decisao.Infrastructure;
using Xunit;

namespace Decisao.Tests;

public sealed class AuthorizationRouteTests
{
    /// <summary>Builds a synthetic model 55 key for the selected jurisdiction.</summary>
    private static string Key(string code) => code + new string('0',18) + "55" + new string('0',12) + "1" + new string('0',9);

    /// <summary>Ensures an unsupported route cannot silently select another authorizer.</summary>
    [Fact]
    public void NoFallbackForUnknownStateModelOrContingency()
    {
        Assert.Equal(27,NfeJurisdiction.All.Count);
        Assert.Equal(12,NfeJurisdiction.All.Select(x => x.Authorizer).Distinct().Count());
        Assert.Null(NfeJurisdiction.Find("XX"));
        foreach (var key in new[] { "",Key("99"),Key("33").Replace("55","65"),Key("33").Replace('1','9') })
            Assert.Throws<InvalidDataException>(() => SefazXml.Request(FiscalAction.Status,key,""));
    }

    /// <summary>Checks that protocol queries retain the correct service URL and SOAP namespace.</summary>
    [Theory]
    [InlineData("13","/services2/services/NfeConsulta4")]
    [InlineData("51","/nfews/v2/services/NfeConsulta4")]
    [InlineData("21","/NFeConsultaProtocolo4/NFeConsultaProtocolo4.asmx")]
    [InlineData("29","/webservices/NFeConsultaProtocolo4/NFeConsultaProtocolo4.asmx")]
    [InlineData("43","/ws/NfeConsulta/NfeConsulta4.asmx")]
    [InlineData("33","/ws/NfeConsulta/NfeConsulta4.asmx")]
    [InlineData("35","/ws/nfeconsultaprotocolo4.asmx")]
    public void ProtocolLookupKeepsProviderPathAndSoapNamespace(string code,string path)
    {
        using var request = SefazXml.Request(FiscalAction.Lookup,Key(code),"");
        Assert.Equal(path,request.RequestUri!.AbsolutePath);
        Assert.Contains("NFeConsultaProtocolo4/nfeConsultaNF",request.Content!.Headers.ContentType!.ToString());
    }

    /// <summary>Rejects another state's status even when the endpoint is shared.</summary>
    [Fact]
    public void StatusFromAnotherStateOnSameVirtualAuthorizerIsRejected()
    {
        const string response = """
            <Envelope xmlns="http://www.w3.org/2003/05/soap-envelope"><Body>
            <nfeResultMsg xmlns="http://www.portalfiscal.inf.br/nfe/wsdl/NFeStatusServico4">
            <retConsStatServ xmlns="http://www.portalfiscal.inf.br/nfe" versao="4.00">
            <tpAmb>2</tpAmb><cStat>107</cStat><cUF>33</cUF></retConsStatServ></nfeResultMsg></Body></Envelope>
            """;
        Assert.Equal("107",SefazXml.Parse(FiscalAction.Status,response,Key("33"),"").Code);
        Assert.Throws<InvalidDataException>(() => SefazXml.Parse(FiscalAction.Status,response,Key("42"),""));
    }
}
