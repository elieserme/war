using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Infrastructure;

public sealed record InvoiceEnvelope(string Xml,string Digest,int Sequence,DateTime? Deadline,int Attempts = 0);

public static partial class SefazXml
{
    /// <summary>Interprets the authority's response for the submitted invoice event.</summary>
    public static SefazReply InvoiceReply(string response,string key,string type,int sequence,bool lookup)
    {
        if (NfeJurisdiction.DispatchRoute(key)?.Authorizer != "SP") throw new InvalidDataException();
        // Rejects missing or repeated event response elements.
        static XElement One(XElement e,XName n) => e.Elements(n).Take(2).ToArray() is [var item]
            ? item : throw new InvalidDataException();
        var root = Read(response);
        var (service,_,result) = Operation(lookup ? FiscalAction.Lookup : FiscalAction.InvoiceEvent);
        if (root.Name != Soap+"Envelope") throw new InvalidDataException();
        var reply = One(One(One(root,Soap+"Body"),XName.Get("nfeResultMsg",$"{N}/wsdl/{service}")),N+result);
        if (One(reply,N+"tpAmb").Value != "2" || One(reply,N+(lookup ? "cUF" : "cOrgao")).Value != "35" ||
            (string?)reply.Attribute("versao") != (lookup ? "4.00" : "1.00")) throw new InvalidDataException();
        var code = One(reply,N+"cStat").Value;
        XElement ret;
        if (lookup)
        {
            if (One(reply,N+"chNFe").Value != key) throw new InvalidDataException();
            var matches = reply.Elements(N+"procEventoNFe").Select(e => One(e,N+"retEvento"))
                .Where(e => One(One(e,N+"infEvento"),N+"tpEvento").Value == type &&
                    One(One(e,N+"infEvento"),N+"nSeqEvento").Value == sequence.ToString()).Take(2).ToArray();
            if (matches.Length != 1) return new("unconfirmed");
            ret = matches[0];
        }
        else
        {
            if (code != "128") return new("unconfirmed");
            ret = One(reply,N+"retEvento");
        }
        var info = One(ret,N+"infEvento");
        if ((string?)ret.Attribute("versao") != "1.00" || One(info,N+"tpAmb").Value != "2" ||
            One(info,N+"cOrgao").Value != "35" || One(info,N+"chNFe").Value != key ||
            One(info,N+"tpEvento").Value != type || One(info,N+"nSeqEvento").Value != sequence.ToString())
            throw new InvalidDataException();
        code = One(info,N+"cStat").Value;
        if (code != "135" && !(type == "110111" && code == "155")) return new(code);
        var protocol = One(info,N+"nProt").Value;
        if (protocol.Length is not (15 or 17) || !protocol.All(char.IsAsciiDigit)) throw new InvalidDataException();
        return new(code,protocol,ret.ToString(SaveOptions.DisableFormatting));
    }
}

public sealed partial class FiscalQueue
{
    private sealed record EventClaim(Guid Id,int Revision,bool Submit,string Action,InvoiceEnvelope Body,FiscalPacket? Packet);

    /// <summary>Processes one queued invoice event and records its outcome.</summary>
    private async Task<bool> InvoiceEventOne(DispatchScope scope,CompanyScope actor,CancellationToken ct)
    {
        // Serializes event changes against concurrent processing.
        Task Lock(AppDbContext db,CancellationToken token)
        {
            var key = $"fiscal:{scope.TenantId}:{scope.CompanyId}:{scope.StoreId}";
            return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key},0))",token);
        }
        // Appends the event result to its history.
        void Append(AppDbContext db,LocalDocument doc,string action,string status,string request,string? protocol = null)
        {
            db.Add(new DocumentEvent { Id = Ids.New(),TenantId = scope.TenantId,CompanyId = scope.CompanyId,
                StoreId = scope.StoreId,ActorId = scope.WorkerId,DocumentId = doc.Id,Revision = ++doc.Revision,
                CreatedAt = Now,Action = action,Status = status,Request = request,Protocol = protocol });
        }
        var claim = await session.RunAsync(actor,async (db,token) =>
        {
            await Lock(db,token);
            var cutoff = Now.AddMinutes(-2);
            var next = await (from d in db.Set<LocalDocument>()
                join e in db.Set<DocumentEvent>() on new {d.TenantId,d.CompanyId,d.StoreId,DocumentId=d.Id,d.Revision}
                    equals new {e.TenantId,e.CompanyId,e.StoreId,e.DocumentId,e.Revision}
                join j in db.Set<FiscalDispatch>() on new {d.TenantId,d.CompanyId,d.StoreId,DocumentId=d.Id}
                    equals new {j.TenantId,j.CompanyId,j.StoreId,j.DocumentId}
                where d.TenantId == scope.TenantId && d.CompanyId == scope.CompanyId && d.StoreId == scope.StoreId &&
                    d.Model == "55" && d.Status == "validated" && j.Authorizer == "SP" && j.Status == "authorized" &&
                    (e.Action == "nfe_cancel" || e.Action == "nfe_correct") &&
                    (e.Status == "pending" || e.Status == "lookup" && e.CreatedAt <= cutoff)
                orderby e.CreatedAt select new {d,e,j}).FirstOrDefaultAsync(token);
            if (next == null) return null;
            var (doc,evt,job) = (next.d,next.e,next.j);
            var body = JsonSerializer.Deserialize<InvoiceEnvelope>(evt.Request)!;
            var submit = evt.Status == "pending";
            var cert = await db.Set<SigningCredential>().SingleOrDefaultAsync(x => x.TenantId == scope.TenantId &&
                x.CompanyId == scope.CompanyId && x.StoreId == scope.StoreId,token);
            if (body.Attempts >= 8 || submit && body.Deadline <= Now || cert == null || cert.ValidFrom > Now ||
                cert.ValidUntil <= Now || Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body.Xml))) != body.Digest)
            {
                Append(db,doc,evt.Action,"review",evt.Request);
                return new EventClaim(doc.Id,doc.Revision,false,evt.Action,body,null);
            }
            // Persist the lookup-only state before leaving the transaction.
            Append(db,doc,evt.Action,"lookup",JsonSerializer.Serialize(body with { Attempts = body.Attempts + 1 }));
            return new EventClaim(doc.Id,doc.Revision,submit,evt.Action,body,new FiscalPacket(scope,job.AccessKey,body.Xml,cert));
        },ct);
        if (claim == null) return false;
        if (claim.Packet == null) return true;
        SefazReply reply;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            var raw = await transport.Exchange(claim.Packet,claim.Submit ? FiscalAction.InvoiceEvent : FiscalAction.Lookup,timeout.Token);
            reply = SefazXml.InvoiceReply(raw,claim.Packet.Key,claim.Action == "nfe_cancel" ? "110111" : "110110",
                claim.Body.Sequence,!claim.Submit);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or
            OperationCanceledException or System.Xml.XmlException or InvalidDataException or CryptographicException)
        {
            return true;
        }
        if (reply.Protocol == null && (!claim.Submit || reply.Code is not ("215" or "225" or "420" or "501" or "580"))) return true;
        await session.RunAsync(actor,async (db,token) =>
        {
            await Lock(db,token);
            var doc = await db.Set<LocalDocument>().SingleAsync(x => x.TenantId == scope.TenantId &&
                x.CompanyId == scope.CompanyId && x.StoreId == scope.StoreId && x.Id == claim.Id,token);
            if (doc.Revision != claim.Revision) return false;
            Append(db,doc,claim.Action,reply.Protocol == null ? "rejected" : "accepted",JsonSerializer.Serialize(reply),reply.Protocol);
            if (claim.Action == "nfe_cancel" && reply.Protocol != null) doc.Status = "cancelled";
            return true;
        },ct);
        return true;
    }
}
