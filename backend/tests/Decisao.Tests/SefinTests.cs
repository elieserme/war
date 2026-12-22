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
    /// <summary>Simulates national service invoice responses, including loss after submission.</summary>
    private sealed class TestSefin(bool lost) : ISefinTransport
    {
        public int Posts,Reads,CancelPosts;
        public string? Event;
        private string? cancellation;
        public bool Mismatch;
        public string? Archive;
        /// <summary>Packages synthetic XML using the national service response encoding.</summary>
        private static string Pack(string xml)
        {
            using var buffer = new MemoryStream();
            using (var gzip = new GZipStream(buffer,CompressionLevel.Fastest,true)) gzip.Write(Encoding.UTF8.GetBytes(xml));
            return Convert.ToBase64String(buffer.ToArray());
        }
        /// <summary>Returns a simulated national service response for the requested action.</summary>
        public async Task<string> Exchange(FiscalPacket packet,HttpRequestMessage request,CancellationToken ct)
        {
            var prefix = "https://sefin.producaorestrita.nfse.gov.br/API/SefinNacional/";
            var cnpj = packet.Key.Substring(11,14);
            var key = "3550308"+"2"+"2"+cnpj+"0000000000007"+"2612"+"00012"+"1234"+"0";
            var old=key;
            var replacing=packet.Xml.Contains("<subst>");
            if (replacing) key=key[..35]+"8"+key[36..];
            if (request.RequestUri!.AbsoluteUri==prefix+"nfse/"+old+"/eventos/105102/1")
            {
                Assert.Equal(HttpMethod.Get,request.Method);
                var linkId="EVT"+old+"105102001";
                var targetKey=Mismatch?old:key;
                using var signer=X509CertificateLoader.LoadPkcs12(SyntheticPfx(cnpj,"test"),"test",X509KeyStorageFlags.EphemeralKeySet);
                using var signingKey=signer.GetRSAPrivateKey();
                var evt=new XmlDocument {PreserveWhitespace=true,XmlResolver=null};
                evt.LoadXml($"""
                    <evento xmlns="http://www.sped.fazenda.gov.br/nfse" versao="1.02"><infEvento Id="{linkId}"><verAplic>Teste</verAplic><ambGer>2</ambGer><nSeqEvento>1</nSeqEvento><dhProc>2026-12-01T12:00:00-03:00</dhProc><nDFSe>124</nDFSe><pedRegEvento versao="1.02"><infPedReg Id="PRE{old}105102"><tpAmb>2</tpAmb><verAplic>Teste</verAplic><dhEvento>2026-12-01T12:00:00-03:00</dhEvento><CNPJAutor>{cnpj}</CNPJAutor><chNFSe>{old}</chNFSe><e105102><xDesc>Cancelamento de NFS-e por Substituição</xDesc><cMotivo>99</cMotivo><xMotivo>Corrigir descrição do serviço</xMotivo><chSubstituta>{targetKey}</chSubstituta></e105102></infPedReg></pedRegEvento></infEvento></evento>
                    """);
                var signed=new SignedXml(evt) {SigningKey=signingKey};
                var target=new Reference("#"+linkId);
                target.AddTransform(new XmlDsigEnvelopedSignatureTransform());
                signed.AddReference(target);
                signed.KeyInfo.AddClause(new KeyInfoX509Data(signer));
                signed.ComputeSignature();
                evt.DocumentElement!.AppendChild(evt.ImportNode(signed.GetXml(),true));
                return JsonSerializer.Serialize(new {tipoAmbiente=2,eventoXmlGZipB64=Pack(evt.OuterXml)});
            }
            var url=prefix+"nfse/"+key+"/eventos";
            if (request.RequestUri!.AbsoluteUri.StartsWith(url,StringComparison.Ordinal))
            {
                if (request.Method==HttpMethod.Post)
                {
                    CancelPosts++;
                    Assert.Equal(url,request.RequestUri.AbsoluteUri);
                    var payloadJson=await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
                    using var stream=new GZipStream(new MemoryStream(Convert.FromBase64String(
                        Value(payloadJson,"pedidoRegistroEventoXmlGZipB64"))),CompressionMode.Decompress);
                    using var text=new StreamReader(stream);
                    cancellation=await text.ReadToEndAsync(ct);
                    Assert.Contains("PRE"+key+"101101",cancellation);
                    if (lost) throw new IOException("Lost event response");
                }
                else Assert.Equal(url+"/101101/1",request.RequestUri.AbsoluteUri);
                var eventId="EVT"+key+"101101001";
                using var signer=X509CertificateLoader.LoadPkcs12(SyntheticPfx(cnpj,"test"),"test",X509KeyStorageFlags.EphemeralKeySet);
                using var signingKey=signer.GetRSAPrivateKey();
                var evt=new XmlDocument {PreserveWhitespace=true,XmlResolver=null};
                evt.LoadXml($"""
                    <evento xmlns="http://www.sped.fazenda.gov.br/nfse" versao="1.02"><infEvento Id="{eventId}"><verAplic>Teste</verAplic><ambGer>2</ambGer><nSeqEvento>1</nSeqEvento><dhProc>2026-12-01T12:00:00-03:00</dhProc><nDFSe>123</nDFSe>{cancellation}</infEvento></evento>
                    """);
                var signed=new SignedXml(evt) {SigningKey=signingKey};
                var target=new Reference("#"+eventId);
                target.AddTransform(new XmlDsigEnvelopedSignatureTransform());
                signed.AddReference(target);
                signed.KeyInfo.AddClause(new KeyInfoX509Data(signer));
                signed.ComputeSignature();
                evt.DocumentElement!.AppendChild(evt.ImportNode(signed.GetXml(),true));
                Event=evt.OuterXml;
                return JsonSerializer.Serialize(new {tipoAmbiente=2,eventoXmlGZipB64=Pack(Mismatch?
                    Event.Replace("<nDFSe>123","<nDFSe>456"):Event)});
            }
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
                <NFSe xmlns="http://www.sped.fazenda.gov.br/nfse" versao="1.02"><infNFSe Id="NFS{key}"><nNFSe>{(replacing?8:7)}</nNFSe><cStat>100</cStat><dhProc>2026-12-01T12:00:00-03:00</dhProc><emit><CNPJ>{cnpj}</CNPJ><xNome>Serviços de Teste</xNome></emit><valores><vLiq>115.00</vLiq></valores>{packet.Xml}</infNFSe></NFSe>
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

    /// <summary>Exercises the national service invoice lifecycle across scoped clients.</summary>
    private async Task ExerciseSefin(HttpClient c,HttpClient other,string fiscal,Guid store,Guid id,Guid sale,bool lost,Microsoft.Extensions.Configuration.IConfiguration config)
    {
        var path=fiscal+"/homologation/nfse/"+id;
        var dps=fiscal+"/simulation/documents/"+id+"/xml";
        var original=await c.GetStringAsync(dps);
        var pdf=path+"/danfse.pdf";
        // Checks the printable service invoice representation.
        async Task CheckPdf(string url,params string[] labels)
        {
            using var response=await c.GetAsync(url);
            response.EnsureSuccessStatusCode();
            Assert.Equal("application/pdf",response.Content.Headers.ContentType?.MediaType);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var body=Encoding.ASCII.GetString(await response.Content.ReadAsByteArrayAsync());
            Assert.StartsWith("%PDF-1.4",body);
            Assert.EndsWith("%%EOF\n",body);
            foreach(var label in labels.Append("NFS-e SEM VALIDADE JURÍDICA").Append("R$ 115,00").Append("Serviços de Teste"))
                Assert.Contains(Convert.ToHexString(Encoding.Latin1.GetBytes(label)),body);
        }
        await Call(c,pdf,status:404);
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
        var cancel=path+"/cancellation";
        var old=Value(result,"key");
        await CheckPdf(pdf,"AUTORIZADA",old,"Reparo","CPF   12345678909");
        await Call(other,pdf,status:404);
        await Call(c,pdf+"?key=wrong",status:409);
        await Call(c,path+"/original/danfse.pdf",status:404);
        if (lost)
        {
            var initial=fake.Archive;
            var replace=path+"/replacement";
            var change=new {id=Ids.New(),series=1,number=888,originalKey=old,reason="Corrigir descrição do serviço",
                description="Reparo da bomba"};
            await Call(other,replace,change,404);
            await Call(c,replace,change with {description="Reparo"},422);
            await Call(c,replace,change with {originalKey=new string('0',50)},409);
            await Call(c,replace,change,202);
            await Call(c,replace,change);
            await Call(c,replace,change with {description="Reparo diferente"},409);
            await Call(c,replace,change with {id=Ids.New()},409);
            Assert.True(await queue.RunOne(scope,default));
            Assert.Equal("nfse_replace_lookup",Value(await Call(c,path),"status"));
            clock.Time=clock.Time.AddMinutes(3);
            Assert.True(await queue.RunOne(scope,default));
            Assert.Equal("nfse_link_pending",Value(await Call(c,path),"status"));
            fake.Mismatch=true;
            Assert.True(await queue.RunOne(scope,default));
            Assert.Equal("nfse_link_review",Value(await Call(c,path),"status"));
            await CheckPdf(pdf,"SUBSTITUIÇÃO SEM CONFIRMAÇÃO");
            Assert.Equal(initial,await c.GetStringAsync(path+"/xml"));
            await Call(c,replace+"/xml",status:404);
            await Call(c,"../sales-orders/"+sale+"/cancel",new {reason="Aguardando substituição"},409);
            await Call(c,path+"/recheck",new {id=Ids.New(),reason="Conferir vínculo entre notas"},202);
            fake.Mismatch=false;
            clock.Time=clock.Time.AddMinutes(3);
            Assert.True(await queue.RunOne(scope,default));
            result=await Call(c,path);
            Assert.Equal("8",Value(result,"number"));
            Assert.Equal(old,Value(result,"originalKey"));
            Assert.NotEqual(old,Value(result,"key"));
            await CheckPdf(pdf,"AUTORIZADA - SUBSTITUTA","Reparo da bomba","Chave substituída: "+old);
            await CheckPdf(path+"/original/danfse.pdf","SUBSTITUÍDA","Reparo","Chave da substituta: "+Value(result,"key"));
            await Call(other,path+"/original/danfse.pdf",status:404);
            Assert.Equal(initial,await c.GetStringAsync(path+"/original/xml"));
            Assert.Equal(original,await c.GetStringAsync(path+"/original-dps/xml"));
            Assert.Contains("Reparo da bomba",await c.GetStringAsync(dps));
            Assert.Contains("<chSubstda>"+old,await c.GetStringAsync(dps));
            Assert.Contains("<chSubstituta>"+Value(result,"key"),await c.GetStringAsync(replace+"/xml"));
            await Call(other,replace+"/xml",status:404);
            await Call(c,replace,change);
            Assert.Equal(2,fake.Posts);
        }
        await Deliver();
        var monitor=fiscal+"/monitor";
        await Call(c,monitor+"?model=invalid",status:422);
        await Call(c,monitor+"?filter=invalid",status:422);
        await Call(other,monitor,status:404);
        var overview=await Call(c,monitor+"?model=nfse");
        Assert.Equal(2,overview.GetProperty("totals").GetProperty("all").GetInt32());
        Assert.Equal(1,overview.GetProperty("totals").GetProperty("authorized").GetInt32());
        Assert.Equal(1,overview.GetProperty("totals").GetProperty("pending").GetInt32());
        var indicators=fiscal+"/indicators";
        var today=DateOnly.FromDateTime(DateTime.UtcNow);
        var period=$"?from={today.AddDays(-2):yyyy-MM-dd}&to={today:yyyy-MM-dd}";
        await Call(other,indicators+period,status:404);
        await Call(c,indicators+period+"&model=invalid",status:422);
        await Call(c,indicators+"?from=2026-01-01&to=2026-04-01",status:422);
        await Call(c,indicators+"?from=2026-01-02&to=2026-01-01",status:422);
        var daily=(await Call(c,indicators+period+"&model=nfse")).GetProperty("series");
        Assert.Equal(3,daily.GetArrayLength());
        Assert.Equal(2,daily.EnumerateArray().Sum(x=>x.GetProperty("total").GetInt32()));
        Assert.Equal(1,daily.EnumerateArray().Sum(x=>x.GetProperty("authorized").GetInt32()));
        var empty=(await Call(c,indicators+period+"&model=55")).GetProperty("series");
        Assert.All(empty.EnumerateArray(),x=>Assert.Equal(0,x.GetProperty("total").GetInt32()));
        var top=overview.GetProperty("items")[0];
        var more=await Call(c,monitor+"?before="+Id(top));
        Assert.NotEqual(Id(top),Id(Assert.Single(more.GetProperty("items").EnumerateArray())));
        Assert.Empty((await Call(c,monitor+"?model=55")).GetProperty("items").EnumerateArray());
        var mail=path+"/mail";
        var send=new {id=Ids.New(),key=Value(result,"key"),recipient="fiscal@example.invalid"};
        await Call(other,mail,status:404);
        await Call(other,mail,send,404);
        await Call(c,mail,send with {recipient="other@example.invalid"},409);
        await Call(c,mail,send with {recipient="fiscal@example.invalid\r\nBcc: a@b.com"},422);
        await Call(c,mail,send with {key=new string('0',50)},409);
        Assert.Empty((await Call(c,mail)).EnumerateArray());
        var pair=await Task.WhenAll(c.PostAsJsonAsync(mail,send),c.PostAsJsonAsync(mail,send));
        Assert.Equal(new[]{200,202},pair.Select(r=>(int)r.StatusCode).Order());
        foreach(var response in pair) response.Dispose();
        await Call(c,mail,send with {id=Ids.New()},409);
        Assert.Equal("pending",Value((await Call(c,mail))[0],"status"));
        await using (var delayed=db.Source.CreateCommand("UPDATE identity.mail_outbox SET next_attempt=now()-interval '16 minutes' WHERE sent_at IS NULL AND attempts=0"))
            Assert.Equal(1,await delayed.ExecuteNonQueryAsync());
        var waiting=await Call(c,monitor+"?filter=mail_overdue");
        Assert.Equal(id,Id(Assert.Single(waiting.GetProperty("items").EnumerateArray())));
        var outbox=new MailQueue(db.Source);
        for (var attempt=1;attempt<=(lost?6:1);attempt++)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(()=>outbox.Dispatch((_,_)=>throw new IOException(),default));
            Assert.Equal(attempt==6?"failed":"retry",Value((await Call(c,mail))[0],"status"));
            await using var retry=db.Source.CreateCommand("""
                UPDATE identity.mail_outbox SET next_attempt=now() WHERE sent_at IS NULL AND attempts>0 RETURNING payload
                """);
            var ciphertext=Assert.IsType<string>(await retry.ExecuteScalarAsync());
            var alerts=await Call(c,monitor+"?filter=mail_repeated");
            Assert.Equal(attempt is >=3 and <6?1:0,alerts.GetProperty("items").GetArrayLength());
            Assert.DoesNotContain(send.recipient,ciphertext);
            Assert.DoesNotContain(send.key,ciphertext);
        }
        var monitored=await Call(c,monitor+"?filter="+(lost?"mail_failed":"mail_waiting"));
        var row=Assert.Single(monitored.GetProperty("items").EnumerateArray());
        Assert.Equal(id,Id(row));
        Assert.Equal(lost?"failed":"retry",Value(row,"mail"));
        Assert.DoesNotContain(send.recipient,monitored.ToString());
        if (lost) await VerifyNotifications(scope);
        if (lost) await VerifyPreferences(c,other,fiscal,config,scope);
        if(lost) await Call(c,mail,send with {id=Ids.New()},202);
        var delivered=Assert.Single(await Deliver());
        Assert.Equal("restricted_nfse",delivered.Template);
        var snapshot=Assert.IsType<FiscalMail>(delivered.Invoice);
        Assert.Throws<InvalidOperationException>(()=>snapshot.Compose("from@example.invalid",send.recipient,"different@example.invalid"));
        using var message=snapshot.Compose("from@example.invalid",send.recipient,send.recipient);
        Assert.Equal(send.recipient,Assert.Single(message.To).Address);
        Assert.Equal(2,message.Attachments.Count);
        Assert.Equal("application/xml",message.Attachments[0].ContentType.MediaType);
        Assert.Equal("application/pdf",message.Attachments[1].ContentType.MediaType);
        Assert.Equal("DANFSe-"+send.key+".pdf",message.Attachments[1].Name);
        Assert.Equal(await c.GetStringAsync(path+"/xml"),snapshot.Xml);
        Assert.Equal(await c.GetByteArrayAsync(pdf),snapshot.Pdf);
        Assert.Equal("accepted",Value((await Call(c,mail))[0],"status"));
        await Call(c,mail,send with {id=Ids.New()},409);
        var input=new {id=Ids.New(),code=2,reason="Serviço não prestado no teste",key=Value(result,"key")};
        if (lost) await Call(c,cancel,input with {key=old},409);
        await Call(other,cancel,input,404);
        await Call(c,cancel,input with {code=3},422);
        await Call(c,cancel,input with {reason="curto"},422);
        await Call(c,cancel,input,202);
        await Call(c,cancel,input);
        await Call(c,cancel,input with {code=1},409);
        await Call(c,cancel,input with {id=Ids.New()},409);
        await Call(c,cancel+"/xml",status:404);
        await CheckPdf(pdf,"CANCELAMENTO SEM CONFIRMAÇÃO");
        await Call(c,"../sales-orders/"+sale+"/returns",new {id=Ids.New(),reason="Teste de conflito fiscal",
            items=new[] {new {saleItemId=Ids.New(),quantity=1}}},409);
        await Call(c,"../sales-orders/"+sale+"/cancel",new {reason="Teste de conflito fiscal"},409);
        Assert.True(await queue.RunOne(scope,default));
        if (lost)
        {
            Assert.Equal("nfse_cancel_lookup",Value(await Call(c,path),"status"));
            clock.Time=clock.Time.AddMinutes(3);
            fake.Mismatch=true;
            Assert.True(await queue.RunOne(scope,default));
            Assert.Equal("nfse_cancel_review",Value(await Call(c,path),"status"));
            await Call(c,"../sales-orders/"+sale+"/cancel",new {reason="Teste de conflito fiscal"},409);
            await Call(c,path+"/recheck",new {id=Ids.New(),reason="Conferir cancelamento"},202);
            fake.Mismatch=false;
            clock.Time=clock.Time.AddMinutes(3);
            Assert.True(await queue.RunOne(scope,default));
        }
        Assert.Equal("nfse_cancelled",Value(await Call(c,path),"status"));
        await CheckPdf(pdf,"CANCELADA");
        var cancelled=await Call(c,monitor+"?filter=cancellation");
        Assert.Equal("cancelled",Value(Assert.Single(cancelled.GetProperty("items").EnumerateArray()),"state"));
        Assert.Equal(1,cancelled.GetProperty("totals").GetProperty("mail_accepted").GetInt32());
        Assert.Equal(0,cancelled.GetProperty("totals").GetProperty("mail_overdue").GetInt32());
        Assert.Equal(0,cancelled.GetProperty("totals").GetProperty("mail_repeated").GetInt32());
        await Call(c,mail,send with {id=Ids.New()},409);
        Assert.Equal("accepted",Value((await Call(c,mail))[0],"status"));
        Assert.Equal(1,fake.CancelPosts);
        Assert.Equal(fake.Event,await c.GetStringAsync(cancel+"/xml"));
        Assert.Equal(fake.Archive,await c.GetStringAsync(path+"/xml"));
        await Call(other,cancel+"/xml",status:404);
        await Call(c,cancel,input);
    }
}
