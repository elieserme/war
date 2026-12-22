using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Decisao.Domain.Fiscal;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Infrastructure;

public static partial class SefazXml
{
    /// <summary>Interprets the cancellation response against the original request.</summary>
    public static SefazReply CancellationReply(string response,string key,bool lookup)
    {
        if (NfeJurisdiction.DispatchRoute(key)?.Authorizer != "SP65") throw new InvalidDataException();
        // Requires exactly one matching XML element in the cancellation response.
        static XElement One(XElement parent,XName name) =>
            parent.Elements(name).Take(2).ToArray() is [var node] ? node : throw new InvalidDataException();
        // Reads the cancellation status code from the expected element.
        static string Code(XElement parent)
        {
            var code = One(parent,N+"cStat").Value;
            if (One(parent,N+"tpAmb").Value != "2" || code.Length is < 3 or > 4 || !code.All(char.IsAsciiDigit))
                throw new InvalidDataException();
            return code;
        }
        var root = Read(response);
        if (root.Name != Soap+"Envelope") throw new InvalidDataException();
        var (service,_,result) = Operation(lookup ? FiscalAction.Lookup : FiscalAction.Cancel);
        var wrapper = One(One(root,Soap+"Body"),XName.Get("nfeResultMsg",$"{N}/wsdl/{service}"));
        var reply = One(wrapper,N+result);
        var code = Code(reply);
        if (One(reply,N+(lookup ? "cUF" : "cOrgao")).Value != "35" ||
            (string?)reply.Attribute("versao") != (lookup ? "4.00" : "1.00")) throw new InvalidDataException();
        XElement ret;
        if (lookup)
        {
            if (One(reply,N+"chNFe").Value != key) throw new InvalidDataException();
            if (code is not ("101" or "151")) return new(code);
            var matches = reply.Elements(N+"procEventoNFe").Select(x => One(x,N+"retEvento"))
                .Where(x => One(One(x,N+"infEvento"),N+"tpEvento").Value == "110111").Take(2).ToArray();
            if (matches.Length != 1) throw new InvalidDataException();
            ret = matches[0];
        }
        else
        {
            if (code != "128") return new(code);
            ret = One(reply,N+"retEvento");
        }
        var info = One(ret,N+"infEvento");
        if ((string?)ret.Attribute("versao") != "1.00" || One(info,N+"cOrgao").Value != "35" ||
            One(info,N+"chNFe").Value != key || One(info,N+"tpEvento").Value != "110111" ||
            One(info,N+"nSeqEvento").Value != "1") throw new InvalidDataException();
        code = Code(info);
        if (code is not ("135" or "155")) return new(code);
        var protocol = One(info,N+"nProt").Value;
        if (protocol.Length is not (15 or 17) || !protocol.All(char.IsAsciiDigit)) throw new InvalidDataException();
        return new(code,protocol,ret.ToString(SaveOptions.DisableFormatting));
    }
}

public sealed partial class FiscalQueue
{
    /// <summary>Processes one pending cancellation and records whether confirmation still requires lookup.</summary>
    private async Task<bool> CancelOne(DispatchScope scope,CompanyScope actor,CancellationToken ct)
    {
        var claim = await session.RunAsync(actor,async (db,token) =>
        {
            var rows = await db.Set<FiscalDispatch>().FromSql($"""
                SELECT * FROM fiscal.dispatch WHERE tenant_id={scope.TenantId} AND company_id={scope.CompanyId}
                AND store_id={scope.StoreId} AND authorizer='SP65' AND status='authorized'
                AND cancel_status IN ('pending','lookup') AND cancel_next <= {Now}
                ORDER BY cancel_next,document_id LIMIT 1 FOR UPDATE SKIP LOCKED
                """).ToListAsync(token);
            if (rows.SingleOrDefault() is not { } job) return null;
            var submit = job.CancelStatus == "pending";
            if (job.CancelAttempts >= 8 || submit && job.CancelUntil <= Now)
            {
                job.CancelStatus = "review";
                if (submit) job.CancelCode = "window_expired";
                return new CancelClaim(job,null,false);
            }
            var cert = await db.Set<SigningCredential>().SingleOrDefaultAsync(x => x.TenantId == scope.TenantId &&
                x.CompanyId == scope.CompanyId && x.StoreId == scope.StoreId,token);
            if (cert == null || cert.ValidFrom > Now || cert.ValidUntil <= Now || job.CancelXml == null ||
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(job.CancelXml))) != job.CancelDigest)
            {
                job.CancelStatus = "review";
                job.CancelCode = "archive_or_certificate";
                return new CancelClaim(job,null,false);
            }
            // Commit before sending. Even a crash after this point can only lead to a lookup.
            job.CancelStatus = "lookup";
            job.CancelAttempts++;
            job.CancelNext = Now.AddMinutes(2);
            return new CancelClaim(job,new FiscalPacket(scope,job.AccessKey,job.CancelXml,cert),submit);
        },ct);
        if (claim == null) return false;
        if (claim.Packet == null) return true;
        var prior = claim.Job;
        SefazReply reply;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            if (claim.Submit && prior.CancelUntil <= Now) reply = new("window_expired");
            else
            {
                var raw = await transport.Exchange(claim.Packet,claim.Submit ? FiscalAction.Cancel : FiscalAction.Lookup,timeout.Token);
                reply = SefazXml.CancellationReply(raw,prior.AccessKey,!claim.Submit);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or
            OperationCanceledException or System.Xml.XmlException or InvalidDataException or CryptographicException)
        {
            reply = new("exchange_failed");
        }
        await session.RunAsync(actor,async (db,token) =>
        {
            var rows = await db.Set<FiscalDispatch>().FromSql($"""
                SELECT * FROM fiscal.dispatch WHERE tenant_id={scope.TenantId} AND company_id={scope.CompanyId}
                AND store_id={scope.StoreId} AND document_id={prior.DocumentId} FOR UPDATE
                """).ToListAsync(token);
            var job = rows.Single();
            if (job.CancelStatus != "lookup" || job.CancelAttempts != prior.CancelAttempts || job.CancelNext <= Now)
                return false;
            job.CancelCode = reply.Code;
            if (reply.Protocol != null)
            {
                job.CancelStatus = "cancelled";
                job.CancelProtocol = reply.Protocol;
                job.CancelReply = reply.Xml;
            }
            else if (claim.Submit && reply.Code is "215" or "225" or "493" or "501" or "580")
                job.CancelStatus = "rejected";
            else if (job.CancelAttempts >= 8 || reply.Code is "656" or "window_expired")
                job.CancelStatus = "review";
            else job.CancelNext = Now.AddSeconds(Math.Min(3600,60 * (1 << (job.CancelAttempts-1))));
            return true;
        },ct);
        return true;
    }

    private sealed record CancelClaim(FiscalDispatch Job,FiscalPacket? Packet,bool Submit);
}
