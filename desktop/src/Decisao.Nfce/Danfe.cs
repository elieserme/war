using System.Net;
using System.Text;
using System.Xml.Linq;
using QRCoder;

namespace Decisao.Nfce;

// Print from the locally archived XML. Never re-query a mutable product or regenerate the QR payload.
public static class ContingencyDanfe
{
    /// <summary>Maps the fiscal tender code to the receipt label.</summary>
    public static string PaymentName(string code) => code switch
    {
        "05" => "Crediário", "15" => "Boleto",
        "01" => "Dinheiro", "03" => "Crédito", "04" => "Débito", "17" or "20" => "Pix",
        _ => "Pagamento"
    };

    /// <summary>Renders the contingency DANFE from the archived signed document.</summary>
    public static string Html(OfflineNote note)
    {
        XNamespace ns = "http://www.portalfiscal.inf.br/nfe";
        var xml = XElement.Parse(note.SignedXml);
        var info = xml.Element(ns+"infNFe")!;
        var ide = info.Element(ns+"ide")!;
        var emit = info.Element(ns+"emit")!;
        var address = emit.Element(ns+"enderEmit")!;
        var extra = xml.Element(ns+"infNFeSupl")!;
        var key = info.Attribute("Id")!.Value[3..];
        var qr = extra.Element(ns+"qrCode")!.Value;
        // Escapes document text before inserting it into HTML.
        static string H(string value) => WebUtility.HtmlEncode(value);
        // Reads the named field from the fiscal XML.
        string Field(XElement node,string name) => H(node.Element(ns+name)!.Value);
        if (Field(ide,"mod") != "65" || Field(ide,"tpAmb") != "2" || Field(ide,"tpEmis") != "9" ||
            !qr.StartsWith(Regions.Homologation("SP").Qr+"?p="+key+"|3|2|",StringComparison.Ordinal))
            throw new InvalidDataException();
        var png = Convert.ToBase64String(PngByteQRCodeHelper.GetQRCode(qr,QRCodeGenerator.ECCLevel.M,6));
        var rows = new StringBuilder();
        foreach (var product in info.Elements(ns+"det").Select(x => x.Element(ns+"prod")!))
        {
            rows.Append($"<tr><td colspan='2'>{Field(product,"cProd")} {Field(product,"xProd")}</td></tr>");
            rows.Append($"<tr><td>{Field(product,"qCom")} {Field(product,"uCom")} × {Field(product,"vUnCom")}</td><td>{Field(product,"vProd")}</td></tr>");
        }
        var total = info.Element(ns+"total")!.Element(ns+"ICMSTot")!;
        var paid = info.Descendants(ns+"detPag").Select(p => PaymentName(Field(p,"tPag"))+" R$ "+Field(p,"vPag")).ToList();
        if (info.Element(ns+"pag")?.Element(ns+"vTroco") is { } change) paid.Add("Troco R$ "+H(change.Value));
        var consumer = info.Element(ns+"dest")?.Element(ns+"CPF")?.Value;
        return $$"""
            <!doctype html><html lang="pt-BR"><meta charset="utf-8"><title>DANFE NFC-e</title>
            <style>@page{margin:3mm}body{width:72mm;font:12px monospace;text-align:center;overflow-wrap:anywhere}
            table{width:100%;text-align:left;border-block:1px dashed}td:nth-child(2){text-align:right}
            img{width:51mm;image-rendering:pixelated}strong{font-size:14px}</style>
            <strong>HOMOLOGAÇÃO • SEM VALOR FISCAL</strong><p>{{Field(emit,"xNome")}}<br>
            CNPJ {{Field(emit,"CNPJ")}} · IE {{Field(emit,"IE")}}<br>
            {{Field(address,"xLgr")}}, {{Field(address,"nro")}}, {{Field(address,"xBairro")}}<br>
            {{Field(address,"xMun")}} – {{Field(address,"UF")}}</p>
            DANFE NFC-e – Documento Auxiliar da Nota Fiscal de Consumidor Eletrônica
            <p><b>EMITIDA EM CONTINGÊNCIA<br>Pendente de autorização</b></p>
            <table>{{rows}}</table>
            <p>Itens {{info.Elements(ns+"det").Count()}} · Produtos R$ {{Field(total,"vProd")}}<br>
            Desconto R$ {{Field(total,"vDesc")}}<br><strong>Total R$ {{Field(total,"vNF")}}</strong><br>
            {{string.Join("<br>",paid)}}</p>
            Consulte pela chave de acesso em<br>{{Field(extra,"urlChave")}}<p>{{H(key)}}</p>
            {{(consumer == null ? "CONSUMIDOR NÃO IDENTIFICADO" : "CPF "+H(consumer))}}<br>
            NFC-e nº {{Field(ide,"nNF")}} · Série {{Field(ide,"serie")}}<br>{{Field(ide,"dhEmi")}}<br>
            <img alt="QR Code da NFC-e" src="data:image/png;base64,{{png}}"><br>
            <b>EMITIDA EM CONTINGÊNCIA<br>Pendente de autorização</b></html>
            """;
    }
}
