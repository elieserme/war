using Microsoft.EntityFrameworkCore;

namespace Decisao.Infrastructure;

internal static class FiscalMonitoring
{
    internal sealed class MonitorRow
    {
        public Guid Id {get;set;}
        public Guid SaleId {get;set;}
        public string Model {get;set;} = "";
        public DateOnly LocalDay {get;set;}
        public DateTime CreatedAt {get;set;}
        public string Stage {get;set;} = "";
        public string State {get;set;} = "";
        public string? Code {get;set;}
        public string? Mail {get;set;}
        public bool Overdue {get;set;}
        public bool Repeated {get;set;}
        public bool MailOverdue {get;set;}
        public bool MailRepeated {get;set;}
        public bool Dispatched {get;set;}
    }

    /// <summary>Builds the establishment query used by fiscal monitoring.</summary>
    internal static IQueryable<MonitorRow> Rows(AppDbContext db,Guid store,bool manage,bool allSales,DateTime now)
    {
        // One row per sale document. Local simulations never stand in for a SEFAZ authorization.
        var cutoff=now.AddMinutes(-15);
        return db.Database.SqlQuery<MonitorRow>($"""
            SELECT d.id AS "Id", d.sale_id AS "SaleId", d.model AS "Model", d.created_at AS "CreatedAt",
              (d.created_at AT TIME ZONE 'America/Sao_Paulo')::date AS "LocalDay",
              j.document_id IS NOT NULL AS "Dispatched",
              coalesce(CASE
                WHEN j.cancel_status IS NOT NULL THEN j.cancel_status IN ('pending','lookup') AND j.cancel_next<={cutoff}
                WHEN e.action IN ('nfe_cancel','nfe_correct') THEN
                    (e.status='pending' AND e.created_at<={cutoff}) OR (e.status='lookup' AND e.created_at+interval '2 minutes'<={cutoff})
                WHEN j.document_id IS NOT NULL THEN j.status IN ('pending','lookup') AND j.next_attempt<={cutoff}
                WHEN starts_with(d.status,'nfse_') THEN
                    (right(d.status,8)='_pending' AND e.created_at<={cutoff}) OR
                    (right(d.status,7)='_lookup' AND e.created_at+interval '2 minutes'<={cutoff})
                END,false) AS "Overdue",
              coalesce(CASE
                WHEN j.cancel_status IS NOT NULL THEN j.cancel_status IN ('pending','lookup','review') AND j.cancel_attempts>=3
                WHEN e.action IN ('nfe_cancel','nfe_correct') THEN e.status IN ('lookup','review')
                    AND (e.request::jsonb->>'Attempts')::int>=3
                WHEN j.document_id IS NOT NULL THEN j.status IN ('pending','lookup','review') AND j.attempts>=3
                WHEN starts_with(d.status,'nfse_') AND right(d.status,7)='_lookup' AND right(e.action,8)='_attempt'
                    THEN e.request::int>=3
                WHEN starts_with(d.status,'nfse_') AND right(d.status,7)='_review' THEN e.reason='lookup_limit'
                END,false) AS "Repeated",
              coalesce(m.sent_at IS NULL AND m.attempts<6 AND m.next_attempt<={cutoff},false) AS "MailOverdue",
              coalesce(m.sent_at IS NULL AND m.attempts BETWEEN 3 AND 5,false) AS "MailRepeated",
              CASE WHEN j.cancel_status IS NOT NULL OR e.action='nfe_cancel' OR starts_with(d.status,'nfse_cancel')
                   THEN 'cancellation'
                   WHEN e.action='nfe_correct' THEN 'correction'
                   WHEN starts_with(d.status,'nfse_replace') OR starts_with(d.status,'nfse_link') THEN 'replacement'
                   WHEN d.model='nfse' AND starts_with(d.status,'nfse_') OR j.document_id IS NOT NULL THEN 'issue'
                   ELSE 'local' END AS "Stage",
              CASE WHEN j.cancel_status IS NOT NULL THEN j.cancel_status
                   WHEN e.action='nfe_cancel' AND e.status='accepted' THEN 'cancelled'
                   WHEN e.action IN ('nfe_cancel','nfe_correct') AND e.status<>'accepted' THEN e.status
                   WHEN j.document_id IS NOT NULL THEN j.status
                   WHEN d.status='nfse_authorized' THEN 'authorized'
                   WHEN d.status='nfse_cancelled' THEN 'cancelled'
                   WHEN d.status IN ('requested','queued','validated','dps_signed') OR right(d.status,length('_pending'))='_pending' THEN 'pending'
                   WHEN right(d.status,length('_lookup'))='_lookup' THEN 'lookup'
                   WHEN right(d.status,length('_review'))='_review' OR d.status='uncertain' THEN 'review'
                   WHEN d.status='authorized' THEN 'simulated'
                   ELSE d.status END AS "State",
              CASE WHEN j.cancel_status IS NOT NULL THEN j.cancel_code
                   WHEN e.action IN ('nfe_cancel','nfe_correct') THEN NULL
                   WHEN right(d.status,length('_review'))='_review' THEN e.reason ELSE j.code END AS "Code",
              CASE WHEN m.id IS NULL THEN NULL WHEN m.sent_at IS NOT NULL THEN 'accepted'
                   WHEN m.attempts>=6 THEN 'failed' WHEN m.attempts>0 THEN 'retry' ELSE 'pending' END AS "Mail"
            FROM simulation.document d
            JOIN sales.sale s ON (s.tenant_id,s.company_id,s.store_id,s.id)=(d.tenant_id,d.company_id,d.store_id,d.sale_id)
            LEFT JOIN fiscal.dispatch j ON (j.tenant_id,j.company_id,j.store_id,j.document_id)=
              (d.tenant_id,d.company_id,d.store_id,d.id) AND NOT j.is_return
            LEFT JOIN simulation.document_event e ON (e.tenant_id,e.company_id,e.store_id,e.document_id,e.revision)=
              (d.tenant_id,d.company_id,d.store_id,d.id,d.revision)
            LEFT JOIN LATERAL (
              SELECT h.request::uuid AS job FROM simulation.document_event h
              WHERE {manage} AND d.model='nfse' AND h.action='nfse_mail' AND h.protocol=d.protocol
                AND (h.tenant_id,h.company_id,h.store_id,h.document_id)=(d.tenant_id,d.company_id,d.store_id,d.id)
              ORDER BY h.revision DESC LIMIT 1
            ) latest ON true
            LEFT JOIN identity.mail_outbox m ON m.id=latest.job
            WHERE d.tenant_id={db.Scope.TenantId} AND d.company_id={db.Scope.CompanyId} AND d.store_id={store}
              AND ({allSales} OR s.seller_id={db.Scope.ActorId})
            """);
    }

    /// <summary>Aggregates the filtered monitoring records by status.</summary>
    internal static async Task<Dictionary<string,int>> Totals(IQueryable<MonitorRow> rows,bool manage,CancellationToken ct)
    {
        var groups=await rows.GroupBy(r=>new {r.State,r.Stage,r.Mail,r.Overdue,r.Repeated,r.MailOverdue,r.MailRepeated})
            .Select(g=>new {g.Key.State,g.Key.Stage,g.Key.Mail,g.Key.Overdue,g.Key.Repeated,g.Key.MailOverdue,g.Key.MailRepeated,Count=g.Count()}).ToListAsync(ct);
        var totals=new Dictionary<string,int> {
            ["overdue"]=groups.Where(g=>g.Overdue).Sum(g=>g.Count),
            ["repeated"]=groups.Where(g=>g.Repeated).Sum(g=>g.Count),
            ["all"]=groups.Sum(g=>g.Count),
            ["pending"]=groups.Where(g=>g.State is "pending" or "lookup" or "sending").Sum(g=>g.Count),
            ["review"]=groups.Where(g=>g.State=="review").Sum(g=>g.Count),
            ["rejected"]=groups.Where(g=>g.State=="rejected").Sum(g=>g.Count),
            ["cancellation"]=groups.Where(g=>g.Stage=="cancellation").Sum(g=>g.Count),
            ["cancelled"]=groups.Where(g=>g.State=="cancelled").Sum(g=>g.Count),
            ["authorized"]=groups.Where(g=>g.State=="authorized").Sum(g=>g.Count)
        };
        if (manage)
        {
            totals["mail_overdue"]=groups.Where(g=>g.MailOverdue).Sum(g=>g.Count);
            totals["mail_repeated"]=groups.Where(g=>g.MailRepeated).Sum(g=>g.Count);
            totals["mail"]=groups.Where(g=>g.Mail!=null).Sum(g=>g.Count);
            totals["mail_failed"]=groups.Where(g=>g.Mail=="failed").Sum(g=>g.Count);
            totals["mail_waiting"]=groups.Where(g=>g.Mail is "pending" or "retry").Sum(g=>g.Count);
            totals["mail_accepted"]=groups.Where(g=>g.Mail=="accepted").Sum(g=>g.Count);
        }
        return totals;
    }
}
