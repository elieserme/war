namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformSupportFiscalEndpoints
{
    private const string SaoPauloZone = "America/Sao_Paulo";

    private sealed record PlatformReportCol(string Key, string Label, string Kind);
    private sealed record PlatformReportDef(string Title, bool Ranged, bool Totals, PlatformReportCol[] Columns, string Sql);

    private const string MonthsSeriesSql = $"""
        select generate_series(($1::timestamptz at time zone '{SaoPauloZone}'),
            ($2::timestamptz at time zone '{SaoPauloZone}') - interval '1 month', interval '1 month') as m
        """;

    private static readonly Dictionary<string, PlatformReportDef> ReportDefs = new(StringComparer.Ordinal)
    {
        ["revenue"] = new("Receita por mês", true, true,
        [
            new("month", "Mês", "month"), new("invoiced", "Faturado", "money"), new("received", "Recebido", "money"),
            new("refunded", "Reembolsado", "money"), new("net", "Líquido", "money"), new("commissions", "Comissões", "money"),
            new("payingCompanies", "Empresas pagantes", "integer")
        ], $"""
            with months as ({MonthsSeriesSql})
            select to_char(m, 'YYYY-MM'),
                   coalesce((select sum(total) from invoice i where i.status <> 'void'
                       and date_trunc('month', i.period_start at time zone '{SaoPauloZone}') = m), 0),
                   coalesce((select sum(paid_amount) from invoice i where date_trunc('month', i.paid_at at time zone '{SaoPauloZone}') = m), 0),
                   coalesce((select sum(amount) from invoice_refund r where date_trunc('month', r.created_at at time zone '{SaoPauloZone}') = m), 0),
                   coalesce((select sum(paid_amount) from invoice i where date_trunc('month', i.paid_at at time zone '{SaoPauloZone}') = m), 0)
                       - coalesce((select sum(amount) from invoice_refund r where date_trunc('month', r.created_at at time zone '{SaoPauloZone}') = m), 0),
                   coalesce((select sum(amount) from partner_commission c where date_trunc('month', c.created_at at time zone '{SaoPauloZone}') = m), 0),
                   (select count(distinct company_id) from invoice i where i.paid_amount > 0
                       and date_trunc('month', i.paid_at at time zone '{SaoPauloZone}') = m)
            from months order by m
            """),
        ["mrr"] = new("MRR por mês", true, false,
        [
            new("month", "Mês", "month"), new("mrr", "MRR", "money"), new("companies", "Empresas", "integer"),
            new("averageTicket", "Tíquete médio", "money")
        ], $"""
            with months as ({MonthsSeriesSql}),
            paid as (select date_trunc('month', i.period_start at time zone '{SaoPauloZone}') as m, i.company_id,
                i.amount - i.discount as value from invoice i where i.status = 'paid')
            select to_char(months.m, 'YYYY-MM'), coalesce(sum(paid.value), 0), count(distinct paid.company_id),
                   coalesce(round(sum(paid.value) / nullif(count(distinct paid.company_id), 0), 2), 0)
            from months left join paid on paid.m = months.m group by months.m order by months.m
            """),
        ["plans"] = new("Por plano", true, true,
        [
            new("plan", "Plano", "text"), new("price", "Preço", "money"), new("trialing", "Em teste", "integer"),
            new("paying", "Pagantes", "integer"), new("readOnly", "Só leitura", "integer"), new("mrr", "MRR", "money"),
            new("received", "Recebido no período", "money")
        ], $"""
            select p.name, p.price,
                   count(s.company_id) filter (where s.status = 'trialing' and s.last_paid_at is null),
                   count(s.company_id) filter (where {PayingSql}),
                   count(s.company_id) filter (where s.status = 'read_only'),
                   coalesce(sum({EffectivePriceSql}) filter (where {PayingSql}), 0),
                   coalesce((select sum(i.paid_amount) from invoice i where i.plan_id = p.id and i.paid_at >= $1 and i.paid_at < $2), 0)
            from plan p left join subscription s on s.plan_id = p.id
            group by p.id order by p.active desc, p.sort_order, p.price, p.name
            """),
        ["partners"] = new("Por parceiro", true, true,
        [
            new("partner", "Parceiro", "text"), new("referralCode", "Código", "text"), new("companies", "Empresas", "integer"),
            new("revenue", "Receita líquida das empresas", "money"), new("commissions", "Comissões", "money"),
            new("paidOut", "Repassado", "money"), new("balance", "A pagar (hoje)", "money")
        ], $"""
            select pp.name, pp.referral_code, (select count(*) from subscription s where s.partner_id = pp.id),
                   coalesce((select sum(base) from partner_commission c where c.partner_id = pp.id and c.created_at >= $1 and c.created_at < $2), 0),
                   coalesce((select sum(amount) from partner_commission c where c.partner_id = pp.id and c.created_at >= $1 and c.created_at < $2), 0),
                   coalesce((select sum(amount) from partner_payout o where o.partner_id = pp.id
                       and o.paid_at >= ($1::timestamptz at time zone '{SaoPauloZone}')::date
                       and o.paid_at < ($2::timestamptz at time zone '{SaoPauloZone}')::date), 0),
                   coalesce((select sum(amount) from partner_commission c where c.partner_id = pp.id and c.payout_id is null), 0)
            from platform_partner pp order by 5 desc, pp.name
            """),
        ["overdue"] = new("Inadimplência", false, true,
        [
            new("company", "Empresa", "text"), new("cnpj", "CNPJ", "text"), new("invoice", "Fatura", "integer"),
            new("dueAt", "Vencimento", "instant"), new("days", "Dias em atraso", "integer"), new("total", "Valor", "money"),
            new("subscriptionStatus", "Assinatura", "text")
        ], $"""
            select i.company_name, i.company_id, i.number, i.due_at,
                   (now() at time zone '{SaoPauloZone}')::date - (i.due_at at time zone '{SaoPauloZone}')::date,
                   i.total, coalesce(s.status, '')
            from invoice i left join subscription s on s.company_id = i.company_id
            where i.status = 'open' and i.due_at < now() order by i.due_at, i.number
            """),
        ["cancellations"] = new("Cancelamentos", true, false,
        [
            new("company", "Empresa", "text"), new("cnpj", "CNPJ", "text"), new("at", "Quando", "instant"),
            new("kind", "Como", "text"), new("lastPaidAt", "Último pagamento", "instant")
        ], """
            select trade_name, company_id, deleted_at, 'Excluída por inatividade',
                   (select max(paid_at) from invoice i where i.company_id = d.company_id)
            from company_deletion d where deleted_at >= $1 and deleted_at < $2
            union all
            select c.trade_name, s.company_id, s.updated_at, 'Assinatura cancelada', s.last_paid_at
            from subscription s join company c on c.id = s.company_id
            where s.status = 'canceled' and s.updated_at >= $1 and s.updated_at < $2
            order by 3 desc
            """)
    };
}
