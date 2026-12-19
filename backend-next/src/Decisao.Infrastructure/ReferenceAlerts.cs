using Decisao.Domain.Fiscal;
using Decisao.Infrastructure.References;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Infrastructure;

internal static class ReferenceAlerts
{
    internal static bool IsCategory(string kind) => kind is "reference_products" or "reference_changes" or "reference_unavailable";

    internal static async Task<ReferenceEvent?> Latest(AppDbContext db,FiscalTarget target,DateTimeOffset now,CancellationToken ct)
    {
        var json=await db.Set<Issuer>().Where(x=>x.TenantId==target.TenantId &&
            x.CompanyId==target.CompanyId && x.StoreId==target.StoreId)
            .Select(x=>EF.Property<string?>(x,ReferenceHistory.Column)).SingleOrDefaultAsync(ct);
        // A saved revision invalidates every observation before it.
        var item=ReferenceHistory.Read(json).FirstOrDefault();
        return item is {Kind:"checked" or "unavailable"} && item.At<=now &&
            ReferenceHistory.Day(item.At)==ReferenceHistory.Day(now) ? item : null;
    }

    internal static IEnumerable<(string Kind,int Count)> Counts(ReferenceEvent item)
    {
        if (item.Kind=="unavailable") yield return ("reference_unavailable",1);
        var changes=item.Added+item.Changed+item.Missing+item.ExpiringCest;
        if (item.ProductCount>0) yield return ("reference_products",item.ProductCount);
        else if (changes>0) yield return ("reference_changes",changes);
    }

    internal static bool Matches(ReferenceEvent item,FiscalNotice notice) =>
        item.At.UtcDateTime<=notice.ObservedAt && Counts(item).Contains((notice.Kind,notice.Count));

    internal static string Body(ReferenceEvent item,FiscalNotice notice)
    {
        var ncm=item.Kind=="unavailable" ? "NCM indisponível. A consulta será repetida pelo monitor." :
            $"NCM · {item.Added} inclusões, {item.Changed} alterações e {item.Missing} ausências.";
        return FormattableString.Invariant($"""
            Central Fiscal • {FiscalNotice.Rules[notice.Kind].Label}
            Verificação de {item.At.UtcDateTime:dd/MM/yyyy HH:mm} UTC · revisão {item.Revision}
            Empresa {notice.CompanyId}
            Estabelecimento {notice.StoreId}

            {ncm}
            Vínculos CEST vencidos ou a vencer em até 30 dias · {item.ExpiringCest}
            Produtos para conferir · {item.ProductCount}

            Consulte Cobertura → Referências NCM e CEST na Central Fiscal.
            Confirme eventuais ausências na fonte antes de encerrar vigências.
            """);
    }
}
