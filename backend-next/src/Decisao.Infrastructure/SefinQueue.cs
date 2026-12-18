using System.Security.Cryptography;
using System.Text.Json;
using System.Xml;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Infrastructure;

public sealed class SefinQueue(CompanySession session,ISefinTransport transport,TimeProvider clock)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private sealed record Claim(Guid Id,int Revision,bool Submit,int Attempt,FiscalPacket? Packet,SefinCancellation? Cancel=null);

    public async Task<bool> RunOne(DispatchScope scope,CancellationToken ct)
    {
        if (scope.Retail || NfeJurisdiction.Find(scope.State) is not { } region) throw new ArgumentException("Invalid NFSe scope");
        var actor = new CompanyScope(scope.TenantId,scope.CompanyId,scope.WorkerId,Ids.New());
        Task Lock(AppDbContext db,CancellationToken token)
        {
            var key = $"fiscal:{scope.TenantId}:{scope.CompanyId}:{scope.StoreId}";
            return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key},0))",token);
        }
        IQueryable<LocalDocument> Documents(AppDbContext db) => db.Set<LocalDocument>().Where(d =>
            d.TenantId == scope.TenantId && d.CompanyId == scope.CompanyId && d.StoreId == scope.StoreId && d.Model == "nfse");
        void Record(AppDbContext db,LocalDocument doc,string status,string action,string request,string? reason=null)
        {
            doc.Status = status;
            db.Add(new DocumentEvent { Id=Ids.New(),TenantId=scope.TenantId,CompanyId=scope.CompanyId,StoreId=scope.StoreId,
                ActorId=scope.WorkerId,DocumentId=doc.Id,Revision=++doc.Revision,CreatedAt=Now,Action=action,
                Status=status,Request=request,Reason=reason,Protocol=doc.Protocol });
        }
        var claim = await session.RunAsync(actor,async (db,token) =>
        {
            await Lock(db,token);
            var cutoff = Now.AddMinutes(-2);
            var next = await (from d in Documents(db)
                join e in db.Set<DocumentEvent>() on new {d.TenantId,d.CompanyId,d.StoreId,DocumentId=d.Id,d.Revision}
                  equals new {e.TenantId,e.CompanyId,e.StoreId,e.DocumentId,e.Revision}
                where d.Status=="nfse_pending" || d.Status=="nfse_cancel_pending" ||
                    (d.Status=="nfse_lookup" || d.Status=="nfse_cancel_lookup") && e.CreatedAt<=cutoff
                orderby e.CreatedAt select new {d,e}).FirstOrDefaultAsync(token);
            if (next == null) return null;
            var doc = next.d;
            var cancelling=doc.Status.StartsWith("nfse_cancel",StringComparison.Ordinal);
            var prefix=cancelling?"nfse_cancel_":"nfse_";
            var submit = doc.Status==prefix+"pending";
            int previous = next.e.Action==prefix+"attempt" ? int.Parse(next.e.Request,System.Globalization.CultureInfo.InvariantCulture) : 0;
            Claim Review(string reason)
            {
                Record(db,doc,prefix+"review",prefix+"review","{}",reason);
                return new(doc.Id,doc.Revision,false,previous,null);
            }
            if (previous>=8) return Review("lookup_limit");
            if (doc.SignedXml == null || SefinProtocol.Digest(doc.SignedXml)!=doc.Digest) return Review("archive_mismatch");
            string id;
            try { id=SefinProtocol.Identify(doc.SignedXml); }
            catch (Exception ex) when (ex is InvalidDataException or XmlException) { return Review("invalid_dps"); }
            if (!id.AsSpan(3,2).SequenceEqual(region.Code)) return Review("issuer_state_mismatch");
            var cert = await db.Set<SigningCredential>().SingleOrDefaultAsync(x => x.TenantId==scope.TenantId &&
                x.CompanyId==scope.CompanyId && x.StoreId==scope.StoreId,token);
            if (cert == null || cert.ValidFrom>Now || cert.ValidUntil<=Now) return Review("certificate_required");
            SefinCancellation? cancel=null;
            if (cancelling)
            {
                var stored=await db.Set<DocumentEvent>().SingleAsync(e=>e.TenantId==scope.TenantId &&
                    e.CompanyId==scope.CompanyId && e.StoreId==scope.StoreId && e.DocumentId==doc.Id && e.Action=="nfse_cancel",token);
                cancel=JsonSerializer.Deserialize<SefinCancellation>(stored.Request);
                if (cancel==null || cancel.Key!=doc.Protocol) return Review("archive_mismatch");
            }
            // Commit the lookup state before any network call, including event submissions.
            Record(db,doc,prefix+"lookup",prefix+"attempt",(previous+1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                submit ? "submit" : "lookup");
            return new Claim(doc.Id,doc.Revision,submit,previous+1,new FiscalPacket(scope,id,doc.SignedXml,cert),cancel);
        },ct);
        if (claim == null) return false;
        if (claim.Packet is not { } packet) return true;
        SefinArchive? archive = null;
        string? reason = null;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(40));
            using var request = claim.Cancel==null ? SefinProtocol.Request(packet,claim.Submit)
                : SefinProtocol.Cancellation(packet,claim.Cancel,claim.Submit);
            var response = await transport.Exchange(packet,request,deadline.Token);
            if (claim.Cancel!=null) archive=SefinProtocol.Confirm(response,claim.Cancel);
            else if (claim.Submit) archive = SefinProtocol.Decode(response,packet);
            else
            {
                var key = SefinProtocol.AccessKey(response,packet.Key);
                using var read = SefinProtocol.Request(packet,false,key);
                archive = SefinProtocol.Decode(await transport.Exchange(packet,read,deadline.Token),packet,key);
            }
        }
        catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.UnprocessableEntity)
        { reason="request_not_accepted"; }
        catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized)
        { reason="access_denied"; }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or OperationCanceledException)
        { if (claim.Attempt>=8) reason="lookup_limit"; }
        catch (Exception ex) when (ex is XmlException or JsonException or InvalidDataException or FormatException or
            CryptographicException or ArgumentException) { reason="invalid_response"; }
        if (archive==null && reason==null) return true;
        await session.RunAsync(actor,async (db,token) =>
        {
            await Lock(db,token);
            var doc = await Documents(db).SingleAsync(d => d.Id==claim.Id,token);
            var prefix=claim.Cancel==null?"nfse_":"nfse_cancel_";
            if (doc.Revision!=claim.Revision || doc.Status!=prefix+"lookup") return false;
            if (archive==null) Record(db,doc,prefix+"review",prefix+"review","{}",reason);
            else if (claim.Cancel!=null)
                Record(db,doc,"nfse_cancelled","nfse_cancel_archive",JsonSerializer.Serialize(archive),archive.Number);
            else
            {
                doc.Protocol=archive.Key;
                Record(db,doc,"nfse_authorized","nfse_archive",JsonSerializer.Serialize(archive),archive.Number);
            }
            return true;
        },ct);
        return true;
    }
}
