using Decisao.Domain.Fiscal;

namespace Decisao.Infrastructure;

// Only normal NF-e 4.00 homologation. The SOAP operation name and HTTP path
// differ on several authorizers. Never derive a host from request/configuration data.
internal static class NfeHomologation
{
    /// <summary>Resolves the configured homologation endpoint for this fiscal action.</summary>
    public static Uri Endpoint(NfeJurisdiction route,FiscalAction action)
    {
        var service = action switch
        {
            FiscalAction.Status => "NFeStatusServico4",
            FiscalAction.Lookup => "NFeConsultaProtocolo4",
            FiscalAction.Submit => "NFeAutorizacao4",
            FiscalAction.Cancel when route.Authorizer == "SP65" => "NFeRecepcaoEvento4",
            FiscalAction.InvoiceEvent when route.Authorizer == "SP" => "NFeRecepcaoEvento4",
            FiscalAction.Cancel or FiscalAction.InvoiceEvent => throw new InvalidDataException(),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        var legacy = action switch
        {
            FiscalAction.Status => "NfeStatusServico4",
            FiscalAction.Lookup => "NfeConsulta4",
            _ => "NfeAutorizacao4"
        };
        var rs = action switch
        {
            FiscalAction.Status => "NfeStatusServico/NfeStatusServico4.asmx",
            FiscalAction.Lookup => "NfeConsulta/NfeConsulta4.asmx",
            _ => "NfeAutorizacao/NFeAutorizacao4.asmx"
        };
        var path = route.Authorizer switch
        {
            "AM" => "homnfe.sefaz.am.gov.br/services2/services/"+legacy,
            "BA" => $"hnfe.sefaz.ba.gov.br/webservices/{service}/{service}.asmx",
            "GO" => "homolog.sefaz.go.gov.br/nfe/services/"+service,
            "MG" => "hnfe.fazenda.mg.gov.br/nfe2/services/"+service,
            "MS" => "hom.nfe.sefaz.ms.gov.br/ws/"+service,
            "MT" => "homologacao.sefaz.mt.gov.br/nfews/v2/services/"+legacy,
            "PE" => "nfehomolog.sefaz.pe.gov.br/nfe-service/services/"+service,
            "PR" => "homologacao.nfe.sefa.pr.gov.br/nfe/"+service,
            "RS" => "nfe-homologacao.sefazrs.rs.gov.br/ws/"+rs,
            "SP65" => "homologacao.nfce.fazenda.sp.gov.br/ws/"+service+".asmx",
            "SP" => "homologacao.nfe.fazenda.sp.gov.br/ws/"+service.ToLowerInvariant()+".asmx",
            "SVAN" => $"hom.sefazvirtual.fazenda.gov.br/{service}/{service}.asmx",
            "SVRS" => "nfe-homologacao.svrs.rs.gov.br/ws/"+rs,
            _ => throw new InvalidDataException()
        };
        return new Uri("https://"+path);
    }
}
