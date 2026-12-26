using System.Security.Cryptography.X509Certificates;
using System.Xml;
using Unimake.Business.DFe.Servicos;
using Unimake.Business.DFe.Servicos.NFe;
using Unimake.Business.DFe.Utility;
using Unimake.Business.DFe.Xml.NFe;

namespace Decisao.Core.FiscalWorker.Services;

public sealed record SefazStatusRequest(int UfCode, int Model, bool Production, string PfxBase64, string Password);
public sealed record SefazStatusResponse(bool Ok, int StatusCode, string Reason, string? RawXml);

public sealed record EmitNfeRequest(
    int UfCode,
    int Model, // 55 = NF-e, 65 = NFC-e
    bool Production,
    string PfxBase64,
    string Password,
    string NfeXml,
    string? CscId = null,
    string? CscToken = null);

public sealed record EmitNfeResponse(
    bool Authorized,
    int StatusCode,
    string Reason,
    string? AccessKey,
    string? Protocol,
    string? AuthorizedXml,
    string? RawReturnXml);

public sealed record CancelNfeRequest(
    int UfCode,
    int Model,
    bool Production,
    string PfxBase64,
    string Password,
    string EmitterCnpj,
    string AccessKey,
    string Protocol,
    string Justification);

public sealed record CceNfeRequest(
    int UfCode,
    bool Production,
    string PfxBase64,
    string Password,
    string EmitterCnpj,
    string AccessKey,
    int SequenceNumber,
    string CorrectionText);

public sealed record InutilizarNfeRequest(
    int UfCode,
    int Model,
    bool Production,
    string PfxBase64,
    string Password,
    string EmitterCnpj,
    int YearTwoDigits,
    int Series,
    int NumberStart,
    int NumberEnd,
    string Justification);

public sealed record FiscalEventWorkerResponse(
    bool Approved,
    int StatusCode,
    string Reason,
    string? Protocol,
    string? RawReturnXml);

/// <summary>
/// Isolated JIT service using Unimake.DFe for SEFAZ NF-e (55) and NFC-e (65) XML signing,
/// authorization, cancellation (110111), CC-e (110110), and numbering inutilizacao.
/// Kept out of the Native AOT binary to prevent IL2xxx/IL3xxx trimming issues.
/// </summary>
public sealed partial class UnimakeNfeService
{
    public SefazStatusResponse CheckStatus(SefazStatusRequest req)
    {
        using var cert = LoadCert(req.PfxBase64, req.Password);
        var env = req.Production ? TipoAmbiente.Producao : TipoAmbiente.Homologacao;
        var model = req.Model == 65 ? ModeloDFe.NFCe : ModeloDFe.NFe;

        var xml = new ConsStatServ
        {
            Versao = "4.00",
            TpAmb = env,
            CUF = (UFBrasil)req.UfCode
        };

        var config = CreateConfig(req.UfCode, model, env, cert);
        var servico = new StatusServico(xml, config);
        servico.Executar();

        var ret = servico.Result;
        return new SefazStatusResponse(
            Ok: ret?.CStat == 107,
            StatusCode: ret?.CStat ?? 0,
            Reason: ret?.XMotivo ?? "Sem resposta da SEFAZ",
            RawXml: servico.RetornoWSString);
    }

    public EmitNfeResponse Emit(EmitNfeRequest req)
    {
        using var cert = LoadCert(req.PfxBase64, req.Password);
        var env = req.Production ? TipoAmbiente.Producao : TipoAmbiente.Homologacao;
        var model = req.Model == 65 ? ModeloDFe.NFCe : ModeloDFe.NFe;

        var doc = new XmlDocument { PreserveWhitespace = true };
        doc.LoadXml(req.NfeXml);
        var enviNFe = XMLUtility.Deserializar<EnviNFe>(doc);

        var config = CreateConfig(req.UfCode, model, env, cert, req.CscId, req.CscToken);

        if (model == ModeloDFe.NFCe)
        {
            var svc = new Unimake.Business.DFe.Servicos.NFCe.Autorizacao(enviNFe, config);
            svc.Executar();
            var prot = svc.Result?.ProtNFe?.InfProt;
            var cstat = prot?.CStat ?? svc.Result?.CStat ?? 0;
            return new EmitNfeResponse(
                Authorized: cstat is 100 or 150,
                StatusCode: cstat,
                Reason: prot?.XMotivo ?? svc.Result?.XMotivo ?? "Sem retorno SEFAZ",
                AccessKey: prot?.ChNFe,
                Protocol: prot?.NProt,
                AuthorizedXml: svc.NfeProcResult?.GerarXML()?.OuterXml,
                RawReturnXml: svc.RetornoWSString);
        }
        else
        {
            var svc = new Autorizacao(enviNFe, config);
            svc.Executar();
            var prot = svc.Result?.ProtNFe?.InfProt;
            var cstat = prot?.CStat ?? svc.Result?.CStat ?? 0;
            return new EmitNfeResponse(
                Authorized: cstat is 100 or 150,
                StatusCode: cstat,
                Reason: prot?.XMotivo ?? svc.Result?.XMotivo ?? "Sem retorno SEFAZ",
                AccessKey: prot?.ChNFe,
                Protocol: prot?.NProt,
                AuthorizedXml: svc.NfeProcResult?.GerarXML()?.OuterXml,
                RawReturnXml: svc.RetornoWSString);
        }
    }

    public FiscalEventWorkerResponse Cancel(CancelNfeRequest req)
    {
        using var cert = LoadCert(req.PfxBase64, req.Password);
        var env = req.Production ? TipoAmbiente.Producao : TipoAmbiente.Homologacao;
        var model = req.Model == 65 ? ModeloDFe.NFCe : ModeloDFe.NFe;

        var xml = new EnvEvento
        {
            Versao = "1.00",
            IdLote = "000000000000001",
            Evento =
            [
                new Evento
                {
                    Versao = "1.00",
                    InfEvento = new InfEvento(new DetEventoCanc
                    {
                        Versao = "1.00",
                        NProt = req.Protocol,
                        XJust = req.Justification
                    })
                    {
                        COrgao = (UFBrasil)req.UfCode,
                        TpAmb = env,
                        CNPJ = req.EmitterCnpj,
                        ChNFe = req.AccessKey,
                        DhEvento = DateTimeOffset.Now,
                        TpEvento = TipoEventoNFe.Cancelamento,
                        NSeqEvento = 1,
                        VerEvento = "1.00"
                    }
                }
            ]
        };

        var config = CreateConfig(req.UfCode, model, env, cert);
        var svc = new RecepcaoEvento(xml, config);
        svc.Executar();

        var inf = svc.Result?.RetEvento?.FirstOrDefault()?.InfEvento;
        var cstat = inf?.CStat ?? svc.Result?.CStat ?? 0;
        return new FiscalEventWorkerResponse(
            Approved: cstat is 135 or 136 or 155,
            StatusCode: cstat,
            Reason: inf?.XMotivo ?? svc.Result?.XMotivo ?? "Sem retorno SEFAZ",
            Protocol: inf?.NProt,
            RawReturnXml: svc.RetornoWSString);
    }

    public FiscalEventWorkerResponse SendCartaCorrecao(CceNfeRequest req)
    {
        using var cert = LoadCert(req.PfxBase64, req.Password);
        var env = req.Production ? TipoAmbiente.Producao : TipoAmbiente.Homologacao;

        var xml = new EnvEvento
        {
            Versao = "1.00",
            IdLote = "000000000000001",
            Evento =
            [
                new Evento
                {
                    Versao = "1.00",
                    InfEvento = new InfEvento(new DetEventoCCE
                    {
                        Versao = "1.00",
                        XCorrecao = req.CorrectionText
                    })
                    {
                        COrgao = (UFBrasil)req.UfCode,
                        TpAmb = env,
                        CNPJ = req.EmitterCnpj,
                        ChNFe = req.AccessKey,
                        DhEvento = DateTimeOffset.Now,
                        TpEvento = TipoEventoNFe.CartaCorrecao,
                        NSeqEvento = req.SequenceNumber,
                        VerEvento = "1.00"
                    }
                }
            ]
        };

        var config = CreateConfig(req.UfCode, ModeloDFe.NFe, env, cert);
        var svc = new RecepcaoEvento(xml, config);
        svc.Executar();

        var inf = svc.Result?.RetEvento?.FirstOrDefault()?.InfEvento;
        var cstat = inf?.CStat ?? svc.Result?.CStat ?? 0;
        return new FiscalEventWorkerResponse(
            Approved: cstat is 135 or 136,
            StatusCode: cstat,
            Reason: inf?.XMotivo ?? svc.Result?.XMotivo ?? "Sem retorno SEFAZ",
            Protocol: inf?.NProt,
            RawReturnXml: svc.RetornoWSString);
    }

    public FiscalEventWorkerResponse Inutilizar(InutilizarNfeRequest req)
    {
        using var cert = LoadCert(req.PfxBase64, req.Password);
        var env = req.Production ? TipoAmbiente.Producao : TipoAmbiente.Homologacao;
        var model = req.Model == 65 ? ModeloDFe.NFCe : ModeloDFe.NFe;

        var xml = new InutNFe
        {
            Versao = "4.00",
            InfInut = new InutNFeInfInut
            {
                TpAmb = env,
                CUF = (UFBrasil)req.UfCode,
                Ano = req.YearTwoDigits.ToString("D2"),
                CNPJ = req.EmitterCnpj,
                Mod = model,
                Serie = req.Series,
                NNFIni = req.NumberStart,
                NNFFin = req.NumberEnd,
                XJust = req.Justification
            }
        };

        var config = CreateConfig(req.UfCode, model, env, cert);
        var svc = new Inutilizacao(xml, config);
        svc.Executar();

        var inf = svc.Result?.InfInut;
        var cstat = inf?.CStat ?? 0;
        return new FiscalEventWorkerResponse(
            Approved: cstat == 102,
            StatusCode: cstat,
            Reason: inf?.XMotivo ?? "Sem retorno SEFAZ",
            Protocol: inf?.NProt,
            RawReturnXml: svc.RetornoWSString);
    }

    private static X509Certificate2 LoadCert(string pfxBase64, string password)
    {
        var pfxBytes = Convert.FromBase64String(pfxBase64);
        return X509CertificateLoader.LoadPkcs12(pfxBytes, password, X509KeyStorageFlags.EphemeralKeySet);
    }

    private static Configuracao CreateConfig(int ufCode, ModeloDFe model, TipoAmbiente env, X509Certificate2 cert, string? cscId = null, string? cscToken = null)
    {
        var cfg = new Configuracao
        {
            TipoDFe = model == ModeloDFe.NFCe ? TipoDFe.NFCe : TipoDFe.NFe,
            TipoEmissao = TipoEmissao.Normal,
            TipoAmbiente = env,
            Modelo = model,
            CodigoUF = ufCode,
            CertificadoDigital = cert
        };
        if (!string.IsNullOrWhiteSpace(cscId) && !string.IsNullOrWhiteSpace(cscToken))
        {
            cfg.CSC = cscToken;
            if (int.TryParse(cscId, out var idToken))
                cfg.CSCIDToken = idToken;
        }
        return cfg;
    }
}
