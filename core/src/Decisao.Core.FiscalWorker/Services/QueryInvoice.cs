using System.Globalization;
using Unimake.Business.DFe.Servicos;
using Unimake.Business.DFe.Servicos.NFe;
using Unimake.Business.DFe.Xml.NFe;

namespace Decisao.Core.FiscalWorker.Services;

public sealed record InvoiceQuery(string AccessKey, bool Production, string PfxBase64, string Password);

public sealed partial class UnimakeNfeService
{
    // The original key identifies both the state and model, even after a change of settings.
    public EmitNfeResponse QueryInvoice(InvoiceQuery request)
    {
        var key = request.AccessKey;
        if (key is not { Length: 44 } || !key.All(char.IsAsciiDigit) || key.Substring(20, 2) is not ("55" or "65"))
            throw new BadHttpRequestException("Invalid invoice key.");

        using var cert = LoadCert(request.PfxBase64, request.Password);
        var env = request.Production ? TipoAmbiente.Producao : TipoAmbiente.Homologacao;
        var model = key[20] == '6' ? ModeloDFe.NFCe : ModeloDFe.NFe;
        var config = CreateConfig(int.Parse(key.AsSpan(0, 2), CultureInfo.InvariantCulture), model, env, cert);
        var query = new ConsSitNFe { Versao = "4.00", TpAmb = env, ChNFe = key };
        ConsultaProtocolo service = model == ModeloDFe.NFCe
            ? new Unimake.Business.DFe.Servicos.NFCe.ConsultaProtocolo(query, config)
            : new ConsultaProtocolo(query, config);
        service.Executar();
        var result = service.Result;
        var protocol = result?.ProtNFe?.InfProt;
        var code = result?.CStat ?? 0;
        var authorized = code is 100 or 150 && protocol?.ChNFe == key && !string.IsNullOrWhiteSpace(protocol.NProt);
        // A protocol alone is not the signed XML. Do not return it as a downloadable invoice.
        return new EmitNfeResponse(authorized, code, result?.XMotivo ?? "Sem resposta da SEFAZ",
            protocol?.ChNFe, protocol?.NProt, null, null);
    }
}
