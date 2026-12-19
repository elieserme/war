using System.Globalization;
using System.Text;
using System.Xml.Linq;
using QRCoder;

namespace Decisao.Nfce;

// Local restricted-environment copy. Only archived values enter the page.
public static class Danfse
{
    private static readonly XNamespace N="http://www.sped.fazenda.gov.br/nfse";
    private static readonly CultureInfo Br=CultureInfo.GetCultureInfo("pt-BR");
    private static readonly Encoding Western=CodePagesEncodingProvider.Instance.GetEncoding(1252,
        EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback)!;
    private static XElement Child(XElement e,string name) => e.Element(N+name) ?? throw new InvalidDataException();
    private static string Field(XElement e,string name) => Child(e,name).Value;
    private static string Amount(XElement e,string name,bool required=false)
    {
        if (e.Element(N+name)==null && !required) return "-";
        if (!decimal.TryParse(Field(e,name),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var value))
            throw new InvalidDataException();
        return "R$ "+value.ToString("N2",Br);
    }

    public static byte[] Render(string xml,string key,string status,string? related=null)
    {
        var info=Child(XElement.Parse(xml),"infNFSe");
        var dps=Child(Child(info,"DPS"),"infDPS");
        var emit=Child(info,"emit");
        var buyer=dps.Element(N+"toma");
        var service=Child(Child(dps,"serv"),"cServ");
        var values=Child(dps,"valores");
        var totals=Child(info,"valores");
        if (key.Length!=50 || !key.All(char.IsAsciiLetterOrDigit) || (string?)info.Attribute("Id")!="NFS"+key ||
            Field(dps,"tpAmb")!="2" || Field(emit,"CNPJ")!=key.Substring(9,14) ||
            Field(info,"nNFSe").PadLeft(13,'0')!=key.Substring(23,13)) throw new InvalidDataException();
        var date=DateOnly.ParseExact(Field(dps,"dCompet"),"yyyy-MM-dd",CultureInfo.InvariantCulture);
        var issued=DateTimeOffset.Parse(Field(info,"dhProc"),CultureInfo.InvariantCulture);
        var page=new StringBuilder();
        const string ink="0.05 0.13 0.21", muted="0.25 0.33 0.4", red="1 0 0";
        void Box(int x,int y,int w,int h,string color) =>
            page.Append(FormattableString.Invariant($"{color} rg {x} {842-y-h} {w} {h} re f\n"));
        void Text(int x,int y,string value,int size=10,string font="F1",string color=ink)
        {
            // Hex strings keep all XML text separate from PDF operators.
            var text=Convert.ToHexString(Western.GetBytes(value.Normalize()));
            page.Append(FormattableString.Invariant($"{color} rg BT /{font} {size} Tf {x} {842-y} Td <{text}> Tj ET\n"));
        }
        void Label(int x,int y,string value) => Text(x,y,value,8,"F2",muted);
        void Section(int y,string title)
        {
            Box(30,y,535,21,"0.91 0.94 0.96");
            Text(38,y+14,title,9,"F2");
        }
        void Lines(int y,string text,int max)
        {
            var clean=string.Join(" ",text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)).Normalize();
            if (clean.Length>max) throw new InvalidDataException();
            for (var i=0;i<clean.Length;i+=96)
                Text(38,y+12*(i/96),clean.Substring(i,Math.Min(96,clean.Length-i)),9,"F3");
        }
        Box(30,25,535,3,ink);
        Text(36,52,"DANFSe",19,"F2");
        Text(140,51,"Documento Auxiliar da NFS-e",13,"F2");
        Text(140,66,"NFS-e SEM VALIDADE JURÍDICA",9,"F2",red);
        Label(36,88,"CHAVE DE ACESSO");
        Text(36,103,key,11,"F3");
        using var generator=new QRCodeGenerator();
        using var qr=generator.CreateQrCode("https://www.nfse.gov.br/ConsultaPublica/?tpc=1&chave="+key,QRCodeGenerator.ECCLevel.M);
        var matrix=qr.ModuleMatrix;
        page.Append(FormattableString.Invariant($"q 0 0 0 rg {80m/matrix.Count:F6} 0 0 {80m/matrix.Count:F6} 484 731 cm\n"));
        for (int row=0;row<matrix.Count;row++)
            for (int x=0;x<matrix.Count;x++)
                if (matrix[row][x]) page.Append(FormattableString.Invariant($"{x} {matrix.Count-1-row} 1 1 re\n"));
        page.Append("f Q\n");
        Label(36,127,"NÚMERO DA NFS-e"); Label(159,127,"COMPETÊNCIA"); Label(270,127,"GERAÇÃO DA NOTA"); Label(436,127,"SÉRIE / DPS");
        Text(36,143,Field(info,"nNFSe"),11,"F2"); Text(159,143,date.ToString("dd/MM/yyyy",Br));
        Text(270,143,issued.ToString("dd/MM/yyyy HH:mm:ss zzz",Br));
        Text(436,143,Field(dps,"serie")+" / "+Field(dps,"nDPS"),9);
        Text(36,166,status,11,"F2",status=="AUTORIZADA" ? ink : "0.7 0.12 0.08");
        if (related!=null) Text(36,181,related,9,"F3");
        Section(193,"PRESTADOR DO SERVIÇO");
        Lines(230,Field(emit,"xNome"),150);
        Text(38,260,"CNPJ   "+Field(emit,"CNPJ")+"     |     Município de emissão (IBGE)   "+Field(dps,"cLocEmi"));
        Section(273,"TOMADOR DO SERVIÇO");
        Lines(310,buyer?.Element(N+"xNome")?.Value ?? (buyer==null?"Não identificado":"Nome não informado"),150);
        Text(38,340,buyer?.Element(N+"CNPJ") is { } cnpj ? "CNPJ   "+cnpj.Value :
            buyer?.Element(N+"CPF") is { } cpf ? "CPF   "+cpf.Value : "Documento não informado");
        Section(353,"SERVIÇO PRESTADO");
        Text(38,391,"Código nacional   "+Field(service,"cTribNac")+"     |     Município da prestação (IBGE)   "+
            Field(Child(Child(dps,"serv"),"locPrest"),"cLocPrestacao"));
        Lines(413,Field(service,"xDescServ"),2000);
        Section(675,"VALORES DA NOTA");
        Label(38,715,"SERVIÇOS"); Label(217,715,"DESCONTO INCONDICIONAL"); Label(409,715,"ISSQN");
        Text(38,731,Amount(Child(values,"vServPrest"),"vServ",true));
        Text(217,731,values.Element(N+"vDescCondIncond") is { } discount?Amount(discount,"vDescIncond"):"-");
        Text(409,731,Amount(totals,"vISSQN"));
        Label(38,758,"BASE DE CÁLCULO"); Label(217,758,"RETENÇÕES"); Label(409,758,"VALOR LÍQUIDO");
        Text(38,775,Amount(totals,"vBC")); Text(217,775,Amount(totals,"vTotalRet"));
        Text(409,775,Amount(totals,"vLiq",true),11,"F2");
        Box(30,792,535,1,muted);
        Text(36,807,"Produção restrita   /   Cópia local do XML arquivado   /   Sem valor fiscal",9,"F2",muted);
        Text(535,807,"1 / 1",9);
        return Pdf(page.ToString());
    }

    // One A4 page, standard PDF fonts and ASCII-only stream including the vector QR.
    private static byte[] Pdf(string stream)
    {
        var objects=new[] {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 4 0 R /F2 5 0 R /F3 6 0 R >> >> /Contents 7 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >>",
            FormattableString.Invariant($"<< /Length {stream.Length} >>\nstream\n{stream}endstream") };
        var pdf=new StringBuilder("%PDF-1.4\n");
        var table=new StringBuilder("xref\n0 8\n0000000000 65535 f \n");
        for(int i=0;i<objects.Length;i++)
        {
            table.Append(FormattableString.Invariant($"{pdf.Length:D10} 00000 n \n"));
            pdf.Append(FormattableString.Invariant($"{i+1} 0 obj\n{objects[i]}\nendobj\n"));
        }
        var offset=pdf.Length;
        pdf.Append(table).Append(FormattableString.Invariant($"trailer\n<< /Size 8 /Root 1 0 R >>\nstartxref\n{offset}\n%%EOF\n"));
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
