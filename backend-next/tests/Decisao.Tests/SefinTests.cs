using System.IO.Compression;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Decisao.Domain;
using Decisao.Infrastructure;
using Npgsql;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    private sealed class TestSefin(bool lost) : ISefinTransport
    {
        public int Posts,Reads;
        public bool Mismatch;
        public string? Archive;
        private static string Pack(string xml)
        {
            using var buffer = new MemoryStream();
            using (var gzip = new GZipStream(buffer,CompressionLevel.Fastest,true)) gzip.Write(Encoding.UTF8.GetBytes(xml));
            return Convert.ToBase64String(buffer.ToArray());
        }
        public async Task<string> Exchange(FiscalPacket packet,HttpRequestMessage request,CancellationToken ct)
        {
            var prefix = "https://sefin.producaorestrita.nfse.gov.br/API/SefinNacional/";
            var cnpj = packet.Key.Substring(11,14);
            var key = "3550308"+"2"+"2"+cnpj+"0000000000007"+"2612"+"00012"+"1234"+"0";
            if (request.Method==HttpMethod.Post)
            {
                Posts++;
                Assert.Equal(prefix+"nfse",request.RequestUri!.AbsoluteUri);
                var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
                using var gzip = new GZipStream(new MemoryStream(Convert.FromBase64String(Value(body,"dpsXmlGZipB64"))),CompressionMode.Decompress);
                using var reader = new StreamReader(gzip);
                Assert.Equal(packet.Xml,await reader.ReadToEndAsync(ct));
                if (lost) throw new IOException("Lost reply");
            }
            else
            {
                Reads++;
                Assert.Equal(HttpMethod.Get,request.Method);
                if (request.RequestUri!.AbsoluteUri==prefix+"dps/"+packet.Key)
                    return JsonSerializer.Serialize(new {tipoAmbiente=2,chaveAcesso=key});
                Assert.Equal(prefix+"nfse/"+key,request.RequestUri.AbsoluteUri);
            }
            using var cert = X509CertificateLoader.LoadPkcs12(SyntheticPfx(cnpj,"test"),"test",X509KeyStorageFlags.EphemeralKeySet);
            using var rsa = cert.GetRSAPrivateKey();
            var xml = new XmlDocument {PreserveWhitespace=true,XmlResolver=null};
            xml.LoadXml($"""
                <NFSe xmlns="http://www.sped.fazenda.gov.br/nfse" versao="1.02"><infNFSe Id="NFS{key}"><nNFSe>7</nNFSe><cStat>100</cStat><emit><CNPJ>{cnpj}</CNPJ></emit>{packet.Xml}</infNFSe></NFSe>
                """);
            var signature = new SignedXml(xml) {SigningKey=rsa};
            var reference = new Reference("#NFS"+key);
            reference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
            signature.AddReference(reference);
            signature.KeyInfo.AddClause(new KeyInfoX509Data(cert));
            signature.ComputeSignature();
            xml.DocumentElement!.AppendChild(xml.ImportNode(signature.GetXml(),true));
            Archive=xml.OuterXml;
            var payload=Mismatch ? Archive.Replace("<cStat>100</cStat>","<cStat>107</cStat>") : Archive;
            return JsonSerializer.Serialize(new {tipoAmbiente=2,idDps=packet.Key,chaveAcesso=key,nfseXmlGZipB64=Pack(payload)});
        }
    }

    private async Task ExerciseSefin(HttpClient c,HttpClient other,string fiscal,Guid store,Guid id,Guid sale,bool lost)
    {
        var path=fiscal+"/homologation/nfse/"+id;
        var dps=fiscal+"/simulation/documents/"+id+"/xml";
        var original=await c.GetStringAsync(dps);
        Assert.True((await Call(c,path)).GetProperty("enabled").GetBoolean());
        await Call(other,path,status:404);
        await Call(c,path+"/xml",status:404);
        var responses=await Task.WhenAll(c.PostAsJsonAsync(path,new {}),c.PostAsJsonAsync(path,new {}));
        Assert.Equal(new[] {200,202},responses.Select(r=>(int)r.StatusCode).Order());
        foreach(var response in responses) response.Dispose();
        await Call(c,"../sales-orders/"+sale+"/cancel",new {reason="Teste de conflito fiscal"},409);
        var cs=new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("DECISAO_TEST_ADMIN"))
            {Database=new NpgsqlConnectionStringBuilder(db.Connection).Database,Pooling=false};
        await using var owner=new NpgsqlConnection(cs.ConnectionString);
        await owner.OpenAsync();
        await using var cmd=new NpgsqlCommand("SELECT tenant_id,company_id FROM simulation.document WHERE id=@id",owner);
        cmd.Parameters.AddWithValue("id",id);
        await using var read=await cmd.ExecuteReaderAsync();
        Assert.True(await read.ReadAsync());
        var scope=new DispatchScope(read.GetGuid(0),read.GetGuid(1),store,Ids.New(),"SP");
        var clock=new DispatchClock();
        var fake=new TestSefin(lost);
        var queue=new SefinQueue(db.Session,fake,clock);
        Assert.False(await queue.RunOne(scope with {CompanyId=Ids.New()},default));
        Assert.False(await queue.RunOne(scope with {StoreId=Ids.New()},default));
        Assert.Single(await Task.WhenAll(queue.RunOne(scope,default),queue.RunOne(scope,default)),v=>v);
        Assert.Equal(1,fake.Posts);
        if(lost)
        {
            Assert.Equal("nfse_lookup",Value(await Call(c,path,new {}),"status"));
            Assert.False(await queue.RunOne(scope,default));
            clock.Time=clock.Time.AddMinutes(3);
            fake.Mismatch=true;
            Assert.True(await queue.RunOne(scope,default));
            Assert.Equal("nfse_review",Value(await Call(c,path),"status"));
            await Call(c,path+"/xml",status:404);
            var retry=new {id=Ids.New(),reason="Revisar o retorno da Sefin"};
            await Call(c,path+"/recheck",retry,202);
            await Call(c,path+"/recheck",retry);
            await Call(c,path+"/recheck",retry with {id=Ids.New()},409);
            fake.Mismatch=false;
            clock.Time=clock.Time.AddMinutes(3);
            Assert.True(await queue.RunOne(scope,default));
        }
        var result=await Call(c,path);
        Assert.Equal("nfse_authorized",Value(result,"status"));
        Assert.Equal("7",Value(result,"number"));
        Assert.Equal(fake.Archive,await c.GetStringAsync(path+"/xml"));
        Assert.Equal(original,await c.GetStringAsync(dps));
        await Call(other,path+"/xml",status:404);
        Assert.False(await queue.RunOne(scope,default));
        Assert.Equal(1,fake.Posts);
        Assert.Equal(lost?4:0,fake.Reads);
    }
}
