using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Infrastructure;

public sealed record DispatchScope(Guid TenantId,Guid CompanyId,Guid StoreId,Guid WorkerId,string State,bool Retail = false);
public sealed record FiscalPacket(DispatchScope Scope,string Key,string Xml,SigningCredential Credential);
public interface ISefazTransport
{
    /// <summary>Exchanges a fiscal action with the configured authorizer transport.</summary>
    Task<string> Exchange(FiscalPacket packet,FiscalAction action,CancellationToken ct);
}

/// <summary>Coordinates durable SEFAZ work with an external transport. A lost response can require lookup before retry.</summary>
public sealed partial class FiscalQueue(CompanySession session,ISefazTransport transport,TimeProvider clock)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Processes one eligible dispatch and separates external calls from durable state changes.</summary>
    public Task<bool> RunOne(DispatchScope scope,CancellationToken ct) =>
        OperationMetrics.Poll(scope.Retail ? "nfce" : "nfe", async () => await Process(scope, ct)
            ? OperationMetrics.QueueResult.Processed : OperationMetrics.QueueResult.Idle, ct);

    private async Task<bool> Process(DispatchScope scope, CancellationToken ct)
    {
        var route = NfeJurisdiction.Find(scope.State) ?? throw new ArgumentException("Unknown issuer state");
        if (scope.Retail)
        {
            if (scope.State != "SP") throw new ArgumentException("Unsupported retail state");
            route = route with { Authorizer = "SP65" };
        }
        var actor = new CompanyScope(scope.TenantId,scope.CompanyId,scope.WorkerId,Ids.New());
        if (!scope.Retail && scope.State == "SP" && await InvoiceEventOne(scope,actor,ct)) return true;
        if (scope.Retail && await CancelOne(scope,actor,ct)) return true;
        if (scope.Retail && transport is IInvalidationTransport invalidator &&
            await InvalidateOne(scope,actor,invalidator,ct)) return true;
        // Claim work in a short transaction. The transport must not hold a row lock while waiting for the authority.
        var claim = await session.RunAsync(actor,async (db,token) =>
        {
            var rows = await db.Set<FiscalDispatch>().FromSql($"""
                SELECT * FROM fiscal.dispatch WHERE tenant_id={scope.TenantId} AND company_id={scope.CompanyId}
                AND store_id={scope.StoreId} AND authorizer={route.Authorizer} AND left(access_key,2)={route.Code}
                AND status IN ('pending','lookup') AND next_attempt <= {Now}
                ORDER BY next_attempt, document_id LIMIT 1 FOR UPDATE SKIP LOCKED
                """).ToListAsync(token);
            var job = rows.SingleOrDefault();
            if (job == null) return null;
            if (job.Attempts >= 8)
            {
                job.Status = "review";
                return job;
            }
            job.Attempts++;
            job.NextAttempt = Now.AddMinutes(2);
            return job;
        },ct);
        if (claim == null) return false;
        if (claim.Status == "review") return true;

        // Fence late responses from expired leases. No HTTP request holds a database lock.
        // Persists a dispatch transition in a new scoped transaction.
        Task<bool> Change(Action<FiscalDispatch> edit) => session.RunAsync(actor,async (db,token) =>
        {
            var rows = await db.Set<FiscalDispatch>().FromSql($"""
                SELECT * FROM fiscal.dispatch WHERE tenant_id={scope.TenantId} AND company_id={scope.CompanyId}
                AND store_id={scope.StoreId} AND document_id={claim.DocumentId} FOR UPDATE
                """).ToListAsync(token);
            var job = rows.Single();
            // Attempt numbers can repeat in a new lookup cycle. PostgreSQL stores microseconds.
            if (job.Attempts != claim.Attempts || job.NextAttempt.Ticks / 10 != claim.NextAttempt.Ticks / 10 ||
                job.NextAttempt <= Now || job.Status is not ("lookup" or "pending"))
                return false;
            edit(job);
            return true;
        },ct);

        var packet = await session.RunAsync(actor,async (db,token) =>
        {
            var store = scope.StoreId;
            // Restricts the dispatch query to the current establishment.
            IQueryable<T> Rows<T>() where T : EstablishmentRow => db.Set<T>().Where(x =>
                x.TenantId == scope.TenantId && x.CompanyId == scope.CompanyId && x.StoreId == store);
            var cert = await Rows<SigningCredential>().SingleOrDefaultAsync(token);
            var xml = claim.IsReturn
                ? await Rows<FiscalReturn>().Where(x => x.Id == claim.DocumentId)
                    .Select(x => x.SignedXml).SingleOrDefaultAsync(token)
                : await Rows<LocalDocument>().Where(x => x.Id == claim.DocumentId && x.Status == "validated")
                    .Select(x => x.SignedXml).SingleOrDefaultAsync(token);
            if (cert == null || cert.ValidFrom > Now || cert.ValidUntil <= Now || xml == null ||
                SefazXml.Inspect(xml,claim.Digest,claim.AccessKey.Substring(6,14)) != claim.AccessKey) return null;
            return new FiscalPacket(scope,claim.AccessKey,xml,cert);
        },ct);
        if (packet == null)
        {
            await Change(x => { x.Status = "review"; x.Code = "archive_or_certificate"; });
            return true;
        }

        // Schedules a later attempt and retains the failure code.
        void Retry(FiscalDispatch job,string code)
        {
            job.Code = code;
            if (job.Attempts >= 8 || code == "656") job.Status = "review";
            job.NextAttempt = Now.AddSeconds(Math.Min(3600,60 * (1 << (job.Attempts-1))));
        }
        // Executes the selected authorizer action and interprets its reply.
        async Task<SefazReply> Exchange(FiscalAction action)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(25));
            var response = await transport.Exchange(packet,action,deadline.Token);
            return SefazXml.Parse(action,response,packet.Key,packet.Xml);
        }

        var lookup = claim.Status == "lookup";
        try
        {
            if (!lookup)
            {
                var cutoff = Now.AddMinutes(-3);
                var recent = await session.RunAsync(actor,(db,token) => db.Set<FiscalDispatch>()
                    .Where(x => x.TenantId == scope.TenantId && x.CompanyId == scope.CompanyId &&
                        x.StoreId == scope.StoreId && x.Authorizer == route.Authorizer && x.AccessKey.StartsWith(route.Code) &&
                        x.CheckedAt > cutoff && x.ServiceCode != null)
                    .OrderByDescending(x => x.CheckedAt).Select(x => new { x.ServiceCode,x.CheckedAt })
                    .FirstOrDefaultAsync(token),ct);
                var status = recent?.ServiceCode ?? (await Exchange(FiscalAction.Status)).Code;
                var active = await Change(x =>
                {
                    x.ServiceCode = status;
                    x.CheckedAt = recent?.CheckedAt ?? Now;
                    // Commit uncertainty BEFORE the first byte can reach the authorizer.
                    if (status == "107") x.Status = "lookup";
                    else Retry(x,status);
                });
                if (!active || status != "107") return true;
            }
            var reply = await Exchange(lookup ? FiscalAction.Lookup : FiscalAction.Submit);
            await Change(x =>
            {
                x.Code = reply.Code;
                if (reply.Protocol != null)
                {
                    x.Status = "authorized";
                    x.Protocol = reply.Protocol;
                    x.ProtocolXml = reply.Xml;
                }
                else if (reply.Code is "103" or "105" or "108" or "109" or "204" or "217" or "539" or "656" or "999")
                    Retry(x,reply.Code);
                else x.Status = !lookup && reply.Code is "215" or "225" or "227" or "228" or "229"
                    ? "rejected" : "review";
            });
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or
            OperationCanceledException or System.Xml.XmlException or InvalidDataException or System.Security.Cryptography.CryptographicException)
        {
            await Change(x => Retry(x,"exchange_failed"));
        }
        return true;
    }
}
