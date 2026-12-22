using System.Buffers.Binary;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Decisao.Domain;
using Decisao.Infrastructure.References;
using Decisao.Domain.Fiscal;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Infrastructure;

public sealed record FiscalTarget(Guid TenantId,Guid CompanyId,Guid StoreId,string Recipient,string MinimumPriority="warning",string[]? AdditionalRecipients=null)
{
    public string[] Allowed => [Recipient,.. AdditionalRecipients??[]];
    public bool Valid => Allowed.Length<=10 && Allowed.All(FiscalMail.ValidAddress) &&
        Allowed.Distinct(StringComparer.OrdinalIgnoreCase).Count()==Allowed.Length && TenantId!=Guid.Empty && CompanyId!=Guid.Empty && StoreId!=Guid.Empty &&
        FiscalMail.ValidAddress(Recipient) && MinimumPriority is "warning" or "critical";
}

public sealed record FiscalNotice(Guid TenantId,Guid CompanyId,Guid StoreId,string Kind,int Count,DateTime ObservedAt)
{
    internal static readonly Dictionary<string,(bool Critical,string Label)> Rules=new()
    {
        [StockExpiry.Kind]=(false,"Estoque com validade vencida ou próxima"),
        ["reference_products"]=(true,"Produtos com alterações de NCM ou vigências de CEST a conferir"),
        ["reference_changes"]=(false,"Alterações de NCM ou vigências de CEST sem produtos afetados"),
        ["reference_unavailable"]=(false,"Consulta da tabela NCM indisponível"),
        ["certificate_missing"]=(true,"Certificado A1 ausente"),
        ["certificate_invalid"]=(true,"Certificado A1 fora da validade"),
        ["certificate_expiring"]=(false,"Certificado A1 vence em até 30 dias"),
        ["rejected"]=(true,"Rejeições fiscais"),
        ["overdue"]=(true,"Fila fiscal atrasada"),
        ["repeated"]=(false,"Tentativas fiscais sem resolução"),
        ["mail_failed"]=(true,"Envios de documentos com tentativas esgotadas"),
        ["mail_overdue"]=(true,"Fila de e-mail fiscal atrasada"),
        ["mail_repeated"]=(false,"Falhas repetidas de e-mail fiscal")
    };

    /// <summary>Determines the certificate condition for the alert.</summary>
    internal static string? Certificate(DateTime now,DateTime? from,DateTime? until) =>
        until==null ? "certificate_missing" : from>now || until<=now ? "certificate_invalid" :
        until<=now.AddDays(30) ? "certificate_expiring" : null;

    /// <summary>Builds the alert content from the selected findings.</summary>
    public MailMessage Compose(string from,string recipient,IEnumerable<FiscalTarget> targets)
    {
        var target=targets.SingleOrDefault(t=>t.TenantId==TenantId && t.CompanyId==CompanyId && t.StoreId==StoreId);
        if (target==null || !target.Valid || target.Recipient!=recipient || Count<1 ||
            !Rules.TryGetValue(Kind,out var rule) || !rule.Critical && target.MinimumPriority=="critical")
            throw new InvalidOperationException("Fiscal alert target unavailable.");
        var priority=rule.Critical?"CRÍTICO":"AVISO";
        var text=FormattableString.Invariant($"""
            Homologação • {rule.Label}
            Ocorrências na verificação de {ObservedAt:dd/MM/yyyy HH:mm} UTC · {Count}
            Empresa {CompanyId}
            Estabelecimento {StoreId}

            Confira a situação atual na Central Fiscal antes de agir. Este aviso não reenvia documentos.
            """);
        return new MailMessage(from,recipient,$"[{priority}] Central Fiscal · {rule.Label}",text)
            { Priority=rule.Critical?MailPriority.High:MailPriority.Normal };
    }

    // The outbox primary key survives payload cleanup. Reference checks follow the São Paulo calendar. Other rules retain UTC keys.
    /// <summary>Derives a stable daily identity to prevent repeated notifications.</summary>
    internal Guid DailyId(string? additionalRecipient=null)
    {
        var date=Kind==StockExpiry.Kind || ReferenceAlerts.IsCategory(Kind)
            ? ReferenceHistory.Day(new DateTimeOffset(ObservedAt,TimeSpan.Zero)).ToDateTime(TimeOnly.MinValue)
            : ObservedAt.Date;
        var day=new DateTimeOffset(date,TimeSpan.Zero);
        var identity=FormattableString.Invariant($"fiscal-alert-v1/{TenantId}/{CompanyId}/{StoreId}/{Kind}/{day:yyyyMMdd}");
        if (additionalRecipient!=null) identity+="/"+additionalRecipient.ToUpperInvariant();
        var bytes=SHA256.HashData(Encoding.UTF8.GetBytes(identity)).AsSpan(0,16);
        Span<byte> timestamp=stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(timestamp,day.ToUnixTimeMilliseconds());
        timestamp[2..].CopyTo(bytes);
        bytes[6]=(byte)((bytes[6]&15)|0x70);
        bytes[8]=(byte)((bytes[8]&63)|0x80);
        return new Guid(bytes,bigEndian:true);
    }
}

/// <summary>Uses the supplied clock and scoped sessions to select, prepare and track fiscal notices.</summary>
public sealed class FiscalNotifications(CompanySession session,TimeProvider clock)
{
    /// <summary>Prepares eligible notifications from the current fiscal state.</summary>
    public Task<MailMessage?> Prepare(FiscalTarget target,Guid worker,FiscalNotice notice,string recipient,string from,CancellationToken ct)
    {
        if (!target.Valid || target.TenantId!=notice.TenantId || target.CompanyId!=notice.CompanyId ||
            target.StoreId!=notice.StoreId) throw new InvalidOperationException("Incorrect alert scope.");
        var scope=new CompanyScope(target.TenantId,target.CompanyId,worker,Ids.New());
        return session.RunAsync<MailMessage?>(scope,async (db,token)=>
        {
            if (!await db.Stores.AnyAsync(s=>s.Id==target.StoreId,token)) return null;
            var policy=await FiscalPreferences.Load(db,target,token);
            if (!policy.Valid(target) || !policy.Recipients.Contains(recipient) || !policy.Includes(notice.Kind)) return null;
            if (!policy.Open(clock.GetUtcNow().UtcDateTime)) throw new OutsideAlertWindow();
            if (notice.Kind==StockExpiry.Kind)
            {
                var now=clock.GetUtcNow();
                if (ReferenceHistory.Day(now)!=ReferenceHistory.Day(new DateTimeOffset(notice.ObservedAt,TimeSpan.Zero))) return null;
                var count=await StockExpiry.Count(db,target,policy,ReferenceHistory.Day(now),token);
                if (count==0) return null;
                notice=notice with {Count=count};
            }
            var reference=ReferenceAlerts.IsCategory(notice.Kind)
                ? await ReferenceAlerts.Latest(db,target,clock.GetUtcNow(),token) : null;
            if (ReferenceAlerts.IsCategory(notice.Kind) &&
                (reference==null || !ReferenceAlerts.Matches(reference,notice))) return null;
            var message=notice.Compose(from,recipient,[target with {Recipient=recipient,AdditionalRecipients=null,
                MinimumPriority=policy.MinimumPriority}]);
            if (reference!=null) message.Body=ReferenceAlerts.Body(reference,notice);
            if (notice.Kind==StockExpiry.Kind)
                message.Body=$"Estabelecimento {target.StoreId} · {notice.Count} lotes ou séries com saldo e validade vencida ou próxima. Consulte Estoque → Lotes e séries para conferir datas e quantidades.";
            return message;
        },ct);
    }

    /// <summary>Checks one alert target and schedules the resulting notifications.</summary>
    public Task<int> Scan(FiscalTarget target,Guid worker,Func<string,string> protect,CancellationToken ct)
    {
        if (!target.Valid || worker==Guid.Empty) throw new ArgumentException("Invalid fiscal notification configuration.");
        var scope=new CompanyScope(target.TenantId,target.CompanyId,worker,Ids.New());
        return session.RunAsync(scope,async (db,token)=>
        {
            var store=target.StoreId;
            if (!await db.Stores.AnyAsync(s=>s.Id==store,token)) return 0;
            var lockKey=$"fiscal-alert:{scope.TenantId}:{scope.CompanyId}:{store}";
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey},0))",token);
            var now=clock.GetUtcNow().UtcDateTime;
            var policy=await FiscalPreferences.Load(db,target,token);
            if (!policy.Valid(target) || !policy.Enabled || !policy.Open(now)) return 0;
            var totals=await FiscalMonitoring.Totals(FiscalMonitoring.Rows(db,store,true,true,now),true,token);
            var cert=await db.Set<SigningCredential>().Where(c=>c.TenantId==scope.TenantId && c.CompanyId==scope.CompanyId &&
                c.StoreId==store).Select(c=>new {c.ValidFrom,c.ValidUntil}).SingleOrDefaultAsync(token);
            if (FiscalNotice.Certificate(now,cert?.ValidFrom,cert?.ValidUntil) is { } kind) totals[kind]=1;
            if (policy.Categories.Any(ReferenceAlerts.IsCategory) &&
                await ReferenceAlerts.Latest(db,target,new DateTimeOffset(now),token) is { } latest)
                foreach (var (category,count) in ReferenceAlerts.Counts(latest)) totals[category]=count;
            if (policy.Includes(StockExpiry.Kind))
                totals[StockExpiry.Kind]=await StockExpiry.Count(db,target,policy,ReferenceHistory.Day(new DateTimeOffset(now)),token);
            var notices=FiscalNotice.Rules.Where(r=>totals.GetValueOrDefault(r.Key)>0 &&
                policy.Includes(r.Key))
                .Select(r=>new FiscalNotice(scope.TenantId,scope.CompanyId,store,r.Key,totals[r.Key],now))
                .SelectMany(n=>policy.Recipients.Select(recipient=>(Notice:n,Recipient:recipient)))
                .ToDictionary(x=>x.Notice.DailyId(x.Recipient==target.Recipient?null:x.Recipient));
            if (notices.Count==0) return 0;
            var keys=notices.Keys.ToArray();
            var existing=await db.Set<PendingMail>().Where(j=>keys.Contains(j.Id)).Select(j=>j.Id).ToListAsync(token);
            foreach(var (id,notice) in notices)
            {
                if (existing.Contains(id)) continue;
                var mail=new MailMessageData(notice.Recipient,"fiscal_alert",null,Alert:notice.Notice);
                db.Add(new PendingMail {Id=id,Payload=protect(JsonSerializer.Serialize(mail))});
                db.Add(new AlertRecord {TenantId=scope.TenantId,CompanyId=scope.CompanyId,StoreId=store,
                    Id=Ids.New(),ActorId=worker,CreatedAt=now,Kind=notice.Notice.Kind,
                    Recipient=notice.Recipient,JobId=id,Occurrences=notice.Notice.Count});
            }
            return notices.Count-existing.Count;
        },ct);
    }
}
