using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Xml;
using Decisao.Domain;
using Decisao.Infrastructure;
using Decisao.Nfce;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Simulates cancellation and optionally loses the initial response to force a protocol lookup.</summary>
    private sealed class CancelTransport(bool lose) : ISefazTransport
    {
        internal int Sends,Lookups;

        /// <summary>Simulates the cancellation authority including a lost submission response.</summary>
        public async Task<string> Exchange(FiscalPacket packet,FiscalAction action,CancellationToken ct)
        {
            using var request = SefazXml.Request(action,packet.Key,packet.Xml);
            var body = await request.Content!.ReadAsStringAsync(ct);
            var lookup = action == FiscalAction.Lookup;
            if (!lookup)
            {
                Assert.Equal(FiscalAction.Cancel,action);
                Assert.Equal("https://homologacao.nfce.fazenda.sp.gov.br/ws/NFeRecepcaoEvento4.asmx",request.RequestUri!.AbsoluteUri);
                Assert.Contains(packet.Xml,body);
                Sends++;
                if (lose) throw new HttpRequestException();
            }
            else
            {
                Lookups++;
                Assert.DoesNotContain(packet.Xml,body);
                Assert.Contains(packet.Key,body);
            }
            const string ns = "http://www.portalfiscal.inf.br/nfe";
            var ret = $"""
                <retEvento versao="1.00"><infEvento><tpAmb>2</tpAmb><cOrgao>35</cOrgao><cStat>135</cStat>
                <chNFe>{packet.Key}</chNFe><tpEvento>110111</tpEvento><nSeqEvento>1</nSeqEvento>
                <nProt>135260000000002</nProt></infEvento></retEvento>
                """;
            var service = lookup ? "NFeConsultaProtocolo4" : "NFeRecepcaoEvento4";
            var xml = lookup
                ? $"""<retConsSitNFe xmlns="{ns}" versao="4.00"><tpAmb>2</tpAmb><cUF>35</cUF><cStat>101</cStat><chNFe>{packet.Key}</chNFe><procEventoNFe>{ret}</procEventoNFe></retConsSitNFe>"""
                : $"""<retEnvEvento xmlns="{ns}" versao="1.00"><tpAmb>2</tpAmb><cOrgao>35</cOrgao><cStat>128</cStat>{ret}</retEnvEvento>""";
            var response = $"""
                <Envelope xmlns="http://www.w3.org/2003/05/soap-envelope"><Body>
                <nfeResultMsg xmlns="{ns}/wsdl/{service}">{xml}</nfeResultMsg></Body></Envelope>
                """;
            Assert.Throws<InvalidDataException>(() => SefazXml.CancellationReply(response.Replace("110111","110112"),packet.Key,lookup));
            Assert.Throws<InvalidDataException>(() => SefazXml.CancellationReply(response.Replace("<tpAmb>2","<tpAmb>1"),packet.Key,lookup));
            Assert.Null(SefazXml.CancellationReply(response.Replace(">135<",">136<"),packet.Key,lookup).Protocol);
            return response;
        }
    }

    /// <summary>Checks lookup recovery and separation of fiscal cancellation from commercial reversal.</summary>
    private async Task ExerciseCancellation(HttpClient c,DispatchScope scope,string path,OfflineNote note,
        Guid cash,bool lose,X509Certificate2 cert)
    {
        var cancel = path+"/cancellation";
        var sale = "../sales-orders/"+note.SaleId+"/cancel";
        var input = new { id = Ids.New(),reason = "Venda duplicada sem saída de mercadoria",goodsNotDispatched = true };
        var balance = await Current(c,cash);
        var installments = "../financial-installments?sourceId="+note.SaleId;
        var before = await Call(c,installments);
        Assert.NotEmpty(before.EnumerateArray());
        await Call(c,sale,new { input.reason },409);
        await Call(c,cancel,new { input.id,input.reason,goodsNotDispatched = false },422);
        var calls = await Task.WhenAll(c.PostAsJsonAsync(cancel,input),c.PostAsJsonAsync(cancel,input));
        foreach (var r in calls) Assert.True(r.IsSuccessStatusCode,await r.Content.ReadAsStringAsync());
        Assert.Equal(new[] { 200,202 },calls.Select(x => (int)x.StatusCode).Order());
        foreach (var r in calls) r.Dispose();
        await Call(c,cancel,new { id = Ids.New(),input.reason,input.goodsNotDispatched },409);
        var pending = await Call(c,cancel);
        var doc = new XmlDocument { PreserveWhitespace = true,XmlResolver = null };
        doc.LoadXml(Value(pending,"signedXml"));
        var signature = new SignedXml(doc);
        signature.LoadXml((XmlElement)doc.GetElementsByTagName("Signature")[0]!);
        Assert.True(signature.CheckSignature(cert,true));
        Assert.Equal(input.reason,doc.GetElementsByTagName("xJust")[0]!.InnerText);
        Assert.Equal("135260000000001",doc.GetElementsByTagName("nProt")[0]!.InnerText);
        var clock = new DispatchClock();
        var transport = new CancelTransport(lose);
        var queue = new FiscalQueue(db.Session,transport,clock);
        Assert.Single(await Task.WhenAll(queue.RunOne(scope,default),queue.RunOne(scope,default)),worked => worked);
        if (lose)
        {
            Assert.Equal("lookup",Value(await Call(c,cancel),"status"));
            await Call(c,sale,new { input.reason },409);
            clock.Time = clock.Time.AddMinutes(40);
            Assert.True(await queue.RunOne(scope,default));
        }
        await Call(c,cancel,input);
        Assert.False(await queue.RunOne(scope,default));
        Assert.Equal(1,transport.Sends);
        Assert.Equal(lose ? 1 : 0,transport.Lookups);
        Assert.Equal("cancelled",Value(await Call(c,path),"status"));
        Assert.Equal("135260000000002",Value(await Call(c,cancel),"protocol"));
        Assert.Contains("135260000000001",await c.GetStringAsync(path+"/protocol"));
        await Call(c,path+"/receipt",status:404);
        Assert.Equal(balance,await Current(c,cash));
        Assert.Equal(before.GetRawText(),(await Call(c,installments)).GetRawText());
        await Call(c,sale,new { input.reason });
        await Call(c,sale,new { input.reason },409);
        Assert.Equal("70.00",await Current(c,cash));
        var after = await Call(c,installments);
        Assert.Equal(before.EnumerateArray().Select(x => Id(x)),after.EnumerateArray().Select(x => Id(x)));
        Assert.All(after.EnumerateArray(),part => Assert.Equal("cancelled",Value(part,"status")));
    }
}
