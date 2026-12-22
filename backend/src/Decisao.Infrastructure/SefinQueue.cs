using System.Security.Cryptography;
using System.Text.Json;
using System.Xml;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Infrastructure;

/// <summary>Processes national service invoice submissions, lookups and events through the supplied transport.</summary>
public sealed class SefinQueue(CompanySession session,ISefinTransport transport,TimeProvider clock)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private sealed record Claim(Guid Id,int Revision,bool Submit,int Attempt,FiscalPacket? Packet,SefinCancellation? Cancel=null,
        string Prefix="nfse_",SefinReplacement? Replacement=null,SefinArchive? Candidate=null);

    /// <summary>Processes one outstanding national service submission.</summary>
    public Task<bool> RunOne(DispatchScope scope,CancellationToken ct) =>
        OperationMetrics.Poll("sefin", async () => await Process(scope, ct)
            ? OperationMetrics.QueueResult.Processed : OperationMetrics.QueueResult.Idle, ct);

    private async Task<bool> Process(DispatchScope scope, CancellationToken ct)
    {
        if (scope.Retail || NfeJurisdiction.Find(scope.State) is not { } region) throw new ArgumentException("Invalid NFSe scope");
        var actor = new CompanyScope(scope.TenantId,scope.CompanyId,scope.WorkerId,Ids.New());
        // Serializes changes to the affected service documents.
        Task Lock(AppDbContext db,CancellationToken token)
        {
            var key = $"fiscal:{scope.TenantId}:{scope.CompanyId}:{scope.StoreId}";
            return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key},0))",token);
        }
        // Queries the documents involved in this service operation.
        IQueryable<LocalDocument> Documents(AppDbContext db) => db.Set<LocalDocument>().Where(d =>
            d.TenantId == scope.TenantId && d.CompanyId == scope.CompanyId && d.StoreId == scope.StoreId && d.Model == "nfse");
        // Records the national submission outcome.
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
                where d.Status=="nfse_pending" || d.Status=="nfse_cancel_pending" || d.Status=="nfse_replace_pending" || d.Status=="nfse_link_pending" ||
                    (d.Status=="nfse_lookup" || d.Status=="nfse_cancel_lookup" || d.Status=="nfse_replace_lookup" || d.Status=="nfse_link_lookup") && e.CreatedAt<=cutoff
                orderby e.CreatedAt select new {d,e}).FirstOrDefaultAsync(token);
            if (next == null) return null;
            var doc = next.d;
            var cancelling=doc.Status.StartsWith("nfse_cancel",StringComparison.Ordinal);
            var prefix=cancelling?"nfse_cancel_":doc.Status.StartsWith("nfse_replace_",StringComparison.Ordinal)?
                "nfse_replace_":doc.Status.StartsWith("nfse_link_",StringComparison.Ordinal)?"nfse_link_":"nfse_";
            var submit = prefix!="nfse_link_" && doc.Status==prefix+"pending";
            int previous = next.e.Action==prefix+"attempt" ? int.Parse(next.e.Request,System.Globalization.CultureInfo.InvariantCulture) : 0;
            // Flags an unresolved response for operator review.
            Claim Review(string reason)
            {
                Record(db,doc,prefix+"review",prefix+"review","{}",reason);
                return new(doc.Id,doc.Revision,false,previous,null);
            }
            if (previous>=8) return Review("lookup_limit");
            if (doc.SignedXml == null || SefinProtocol.Digest(doc.SignedXml)!=doc.Digest) return Review("archive_mismatch");
            var xml=doc.SignedXml;
            SefinReplacement? replacement=null;
            SefinArchive? candidate=null;
            if (prefix is "nfse_replace_" or "nfse_link_")
            {
                var events=db.Set<DocumentEvent>().Where(e=>e.TenantId==scope.TenantId && e.CompanyId==scope.CompanyId &&
                    e.StoreId==scope.StoreId && e.DocumentId==doc.Id);
                var signed=await events.Where(e=>e.Action=="sign_dps").OrderByDescending(e=>e.Revision).FirstAsync(token);
                replacement=JsonSerializer.Deserialize<SefinReplacement>(signed.Request);
                if (replacement==null || replacement.Key!=doc.Protocol || replacement.Original!=xml ||
                    replacement.OriginalDigest!=doc.Digest || SefinProtocol.Digest(replacement.Xml)!=replacement.Digest)
                    return Review("archive_mismatch");
                xml=replacement.Xml;
                if (prefix=="nfse_link_")
                {
                    candidate=JsonSerializer.Deserialize<SefinArchive>((await events.SingleAsync(e=>e.Action=="nfse_candidate",token)).Request);
                    if (candidate==null || candidate.Key==doc.Protocol || SefinProtocol.Digest(candidate.Xml)!=candidate.Digest)
                        return Review("archive_mismatch");
                }
            }
            string id;
            try { id=SefinProtocol.Identify(xml); }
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
            return new Claim(doc.Id,doc.Revision,submit,previous+1,new FiscalPacket(scope,id,xml,cert),cancel,prefix,replacement,candidate);
        },ct);
        if (claim == null) return false;
        if (claim.Packet is not { } packet) return true;
        SefinArchive? archive = null;
        string? reason = null;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(40));
            using var request = claim.Candidate!=null ? SefinProtocol.ReplacementEvent(claim.Replacement!.Key)
                : claim.Cancel==null ? SefinProtocol.Request(packet,claim.Submit)
                : SefinProtocol.Cancellation(packet,claim.Cancel,claim.Submit);
            var response = await transport.Exchange(packet,request,deadline.Token);
            if (claim.Candidate!=null) archive=SefinProtocol.ConfirmReplacement(response,claim.Replacement!,claim.Candidate.Key);
            else if (claim.Cancel!=null) archive=SefinProtocol.Confirm(response,claim.Cancel);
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
            var prefix=claim.Prefix;
            if (doc.Revision!=claim.Revision || doc.Status!=prefix+"lookup") return false;
            if (archive==null) Record(db,doc,prefix+"review",prefix+"review","{}",reason);
            else if (claim.Candidate!=null)
            {
                Record(db,doc,"nfse_linked","nfse_link_event",JsonSerializer.Serialize(archive),archive.Number);
                doc.SignedXml=claim.Replacement!.Xml;
                doc.Digest=claim.Replacement.Digest;
                doc.Protocol=claim.Candidate.Key;
                Record(db,doc,"nfse_authorized","nfse_replaced","{}",claim.Candidate.Number);
            }
            else if (claim.Replacement!=null)
            {
                if (archive.Key==claim.Replacement.Key) Record(db,doc,"nfse_replace_review","nfse_replace_review","{}","invalid_response");
                else Record(db,doc,"nfse_link_pending","nfse_candidate",JsonSerializer.Serialize(archive),archive.Number);
            }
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
