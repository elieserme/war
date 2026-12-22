using System.Globalization;
using Decisao.Core.Municipal;
using OpenAC.Net.NFSe;
using OpenAC.Net.NFSe.Configuracao;
using OpenAC.Net.NFSe.Nota;
using OpenAC.Net.NFSe.Providers;

namespace Decisao.Core.FiscalWorker.Services;

public static class MunicipalNfse
{
    public static MunicipalCity City(CityQuery query)
    {
        var city = ProviderManager.Municipios.FirstOrDefault(m => m.Codigo == query.IbgeCode);
        return new(city?.Nome, city?.UF.ToString(), city?.Provedor.ToString(), ProviderManager.Municipios.Count);
    }

    private static OpenNFSe CreateMunicipalClient(int ibgeCode, bool production, byte[] pfxBytes, string pfxPassword)
    {
        var config = new ConfigNFSe();
        config.WebServices.CodigoMunicipio = ibgeCode;
        config.WebServices.Ambiente = production
            ? OpenAC.Net.DFe.Core.Common.DFeTipoAmbiente.Producao
            : OpenAC.Net.DFe.Core.Common.DFeTipoAmbiente.Homologacao;
        config.Arquivos.PathSchemas = Environment.GetEnvironmentVariable("FISCAL_SCHEMAS_PATH") ?? Path.Combine(AppContext.BaseDirectory, "schemas");

        config.Certificados.CertificadoBytes = pfxBytes;
        config.Certificados.Senha = pfxPassword;

        return new OpenNFSe(config);
    }


    public static async Task<MunicipalResult> SendAsync(MunicipalRequest request, CancellationToken ct)
    {
        var (action, ibgeCode, production, pfxBytes, pfxPassword, rpsNumber, rpsSeries, providerCnpj,
            providerIm, customerDocument, customerName, serviceCode, serviceDescription, amount, issRate,
            number, code, reason) = request;
        if (pfxBytes is not { Length: > 0 } || ibgeCode is < 1000000 or > 9999999)
            throw new BadHttpRequestException("Invalid municipality or certificate.");
        var client = CreateMunicipalClient(ibgeCode, production, pfxBytes, pfxPassword);
        if (action == "cancel")
        {
            var result = await client.CancelarNFSeAsync(code, number, reason, ct);
            var messages = result.Erros.Select(e => new MunicipalMessage(e.Codigo ?? "ERR", e.Descricao ?? "Erro na prefeitura"))
                .Concat(result.Alertas.Select(e => new MunicipalMessage(e.Codigo ?? "WARN", e.Descricao ?? ""))).ToArray();
            return new(result.Sucesso && result.Erros.Count == 0, number, null, null, messages);
        }
        if (action == "query")
        {
            var result = await client.ConsultaNFSeAsync(rpsNumber, rpsSeries, ct);
            var item = client.NotasServico.FirstOrDefault();
            return new(result.Sucesso && result.Erros.Count == 0 && item?.IdentificacaoNFSe?.Numero is { Length: > 0 },
                item?.IdentificacaoNFSe?.Numero, item?.IdentificacaoNFSe?.Chave, result.XmlRetorno,
                result.Erros.Select(e => new MunicipalMessage(e.Codigo ?? "ERR", e.Descricao ?? "Erro na prefeitura")).ToArray());
        }
        if (action != "issue") throw new BadHttpRequestException("Unknown operation.");

        var nota = client.NotasServico.AddNew();
        nota.IdentificacaoRps.Numero = rpsNumber.ToString(CultureInfo.InvariantCulture);
        nota.IdentificacaoRps.Serie = rpsSeries;
        nota.IdentificacaoRps.DataEmissao = DateTime.Now;
        nota.Prestador.CpfCnpj = providerCnpj;
        nota.Prestador.InscricaoMunicipal = providerIm;
        nota.Tomador.CpfCnpj = customerDocument;
        nota.Tomador.RazaoSocial = customerName;
        nota.Servico.ItemListaServico = string.IsNullOrWhiteSpace(serviceCode) ? "14.01" : serviceCode;
        nota.Servico.Discriminacao = serviceDescription;
        nota.Servico.CodigoMunicipio = ibgeCode;
        nota.Servico.Valores.ValorServicos = amount;
        nota.Servico.Valores.Aliquota = issRate;
        nota.Servico.Valores.ValorIss = Math.Round(amount * (issRate / 100m), 2, MidpointRounding.AwayFromZero);

        var retorno = await client.EnviarAsync(rpsNumber, sincrono: true, ct);
        var msgs = retorno.Erros
            .Select(e => new MunicipalMessage(e.Codigo ?? "ERR", e.Descricao ?? "Erro na prefeitura"))
            .Concat(retorno.Alertas.Select(a => new MunicipalMessage(a.Codigo ?? "WARN", a.Descricao ?? string.Empty)))
            .ToArray();

        var issuedNumber = client.NotasServico.FirstOrDefault()?.IdentificacaoNFSe?.Numero;
        var accepted = retorno.Sucesso && retorno.Erros.Count == 0;
        return new MunicipalResult(
            Authorized: accepted && !string.IsNullOrWhiteSpace(issuedNumber),
            Number: accepted && !string.IsNullOrWhiteSpace(issuedNumber) ? issuedNumber : null,
            VerificationCode: client.NotasServico.FirstOrDefault()?.IdentificacaoNFSe?.Chave,
            Xml: string.IsNullOrWhiteSpace(retorno.XmlRetorno) ? retorno.XmlEnvio : retorno.XmlRetorno,
            Messages: msgs, Pending: accepted && string.IsNullOrWhiteSpace(issuedNumber));
    }
}
