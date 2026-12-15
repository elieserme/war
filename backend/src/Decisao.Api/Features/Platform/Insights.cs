using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Api.Common;
using Decisao.Api.Common.Http;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Decisao.Api.Features.Platform;

// The dashboard and the reports of the platform (docs/10 §4.2), for the operators. The months
// are those of São Paulo. The money:
//   - MRR now: the monthly price of each paying subscription, with its discount while it lasts;
//     paying is active, past_due, or in the trial with its first month paid ahead (the status
//     turns active only when that month starts); read_only is not;
//   - received: what the invoices paid in the month brought (paid_amount, by paid_at), less the
//     refunds made in the month;
//   - MRR of a past month (report mrr): the invoices of that month's period that were paid,
//     amount less discount (the subscriptions keep no history of their prices).
// The invoices keep company_name, so the companies deleted after the retention stay in them.

public static class Insights
{
    public const string Zone = "America/Sao_Paulo";

    /// <summary>A subscription that brings money (see above)</summary>
    public const string Paying = "(s.status in ('active', 'past_due') or (s.status = 'trialing' and s.last_paid_at is not null))";

    /// <summary>The monthly price of the subscription s of the plan p, with its discount</summary>
    public const string EffectivePrice = """
        p.price * (1 - coalesce(case when s.discount_until is null or s.discount_until > now()
            then s.discount_percent end, 0) / 100)
        """;

    /// <summary>The first instant of the month of "YYYY-MM" in São Paulo</summary>
    public static bool MonthOf(string text, out DateTime start)
    {
        start = default;
        if (!DateTime.TryParseExact(text, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month))
        {
            return false;
        }
        start = new DateTime(month.Year, month.Month, 1, 0, 0, 0, DateTimeKind.Utc) - Clock.SaoPaulo;
        return true;
    }

    public static DateTime ThisMonth()
    {
        var local = Clock.Local(Clock.Now());
        return new DateTime(local.Year, local.Month, 1, 0, 0, 0, DateTimeKind.Utc) - Clock.SaoPaulo;
    }

    /// <summary>The month of the instant in São Paulo, as "YYYY-MM"</summary>
    public static string Text(DateTime start) => Clock.Local(start).ToString("yyyy-MM", CultureInfo.InvariantCulture);

    public static DateTime AddMonths(DateTime start, int months)
    {
        var local = Clock.Local(start).AddMonths(months);
        return new DateTime(local.Year, local.Month, 1, 0, 0, 0, DateTimeKind.Utc) - Clock.SaoPaulo;
    }

    public static string Money(decimal d) => JsonConventions.Scaled(d, 2);

    /// <summary>The rows of a query of the global tables; $1.. are the arguments</summary>
    public static async Task<List<object?[]>> Rows(AppDbContext db, string sql, CancellationToken ct, params object[] args)
    {
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var command = (NpgsqlCommand)db.Database.GetDbConnection().CreateCommand();
            command.CommandText = sql;
            command.Transaction = (NpgsqlTransaction?)db.Database.CurrentTransaction?.GetDbTransaction();
            foreach (var arg in args)
            {
                command.Parameters.Add(new NpgsqlParameter { Value = arg });
            }
            var rows = new List<object?[]>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var row = new object?[reader.FieldCount];
                for (var i = 0; i < row.Length; i++)
                {
                    row[i] = await reader.IsDBNullAsync(i, ct) ? null : reader.GetValue(i);
                }
                rows.Add(row);
            }
            return rows;
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    public static decimal Decimal(object? v) => Convert.ToDecimal(v ?? 0m, CultureInfo.InvariantCulture);

    public static long Long(object? v) => Convert.ToInt64(v ?? 0L, CultureInfo.InvariantCulture);
}

/// <summary>
/// GET /v1/platform/dashboard?month=YYYY-MM: the numbers of the month (default the current one)
/// and of now
/// </summary>
public sealed class PlatformDashboard(AppDbContext db, PlatformAuthenticator authenticator) : EndpointWithoutRequest<JsonObject>
{
    public override void Configure()
    {
        Get("/v1/platform/dashboard");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Operator();
        var start = Insights.ThisMonth();
        if (HttpContext.Request.Query["month"].ToString() is { Length: > 0 } text && !Insights.MonthOf(text, out start))
        {
            throw Problem.Invalid("month", "Use AAAA-MM.").ToException();
        }
        var end = Insights.AddMonths(start, 1);
        var view = new JsonObject { ["month"] = Insights.Text(start) };
        var c = (await Insights.Rows(db, """
            select count(*), count(*) filter (where c.status = 'suspended'),
                count(*) filter (where s.company_id is null), count(*) filter (where s.status = 'trialing'),
                count(*) filter (where s.status = 'active'), count(*) filter (where s.status = 'past_due'),
                count(*) filter (where s.status = 'read_only'), count(*) filter (where s.status = 'canceled')
            from company c left join subscription s on s.company_id = c.id
            """, ct))[0];
        view["companies"] = new JsonObject
        {
            ["total"] = Insights.Long(c[0]), ["blocked"] = Insights.Long(c[1]), ["withoutSubscription"] = Insights.Long(c[2]),
            ["trialing"] = Insights.Long(c[3]), ["active"] = Insights.Long(c[4]), ["pastDue"] = Insights.Long(c[5]),
            ["readOnly"] = Insights.Long(c[6]), ["canceled"] = Insights.Long(c[7]),
        };
        var mrr = (await Insights.Rows(db, $"""
            select coalesce(sum({Insights.EffectivePrice}), 0), count(*) from subscription s
            join plan p on p.id = s.plan_id where {Insights.Paying}
            """, ct))[0];
        view["mrr"] = Insights.Money(Insights.Decimal(mrr[0]));
        view["payingCompanies"] = Insights.Long(mrr[1]);
        var money = (await Insights.Rows(db, """
            select
                coalesce((select sum(paid_amount) from invoice where paid_at >= $1 and paid_at < $2), 0),
                coalesce((select sum(amount) from invoice_refund where created_at >= $1 and created_at < $2), 0),
                coalesce((select sum(amount) from partner_commission where created_at >= $1 and created_at < $2), 0)
            """, ct, start, end))[0];
        var (received, refunded) = (Insights.Decimal(money[0]), Insights.Decimal(money[1]));
        view["revenue"] = new JsonObject
        {
            ["received"] = Insights.Money(received), ["refunded"] = Insights.Money(refunded), ["net"] = Insights.Money(received - refunded),
            ["commissions"] = Insights.Money(Insights.Decimal(money[2])),
        };
        var flow = (await Insights.Rows(db, """
            select
                (select count(*) from company where created_at >= $1 and created_at < $2),
                (select count(*) from subscription where trial_ends_at >= $1 and trial_ends_at < least($2, now())),
                (select count(*) from subscription s where s.trial_ends_at >= $1 and s.trial_ends_at < least($2, now())
                    and exists (select 1 from invoice i where i.company_id = s.company_id and i.paid_amount > 0)),
                (select count(*) from company_deletion where deleted_at >= $1 and deleted_at < $2)
                    + (select count(*) from subscription where status = 'canceled' and updated_at >= $1 and updated_at < $2)
            """, ct, start, end))[0];
        var (ended, converted) = (Insights.Long(flow[1]), Insights.Long(flow[2]));
        view["signups"] = Insights.Long(flow[0]);
        view["trialConversion"] = new JsonObject
        {
            ["ended"] = ended, ["converted"] = converted, ["rate"] = ended > 0 ? Insights.Money(converted * 100m / ended) : null,
        };
        view["cancellations"] = Insights.Long(flow[3]);
        var overdue = (await Insights.Rows(db, """
            select count(distinct company_id), coalesce(sum(total), 0) from invoice where status = 'open' and due_at < now()
            """, ct))[0];
        view["overdue"] = new JsonObject { ["companies"] = Insights.Long(overdue[0]), ["amount"] = Insights.Money(Insights.Decimal(overdue[1])) };
        await Send.OkAsync(view, ct);
    }
}

/// <summary>A column of a report: its key in the rows, its title and its type (text, money, integer, instant, month)</summary>
public sealed record ReportColumn(string Key, string Label, string Kind);

/// <summary>
/// A report: ranged takes from and to (else it is of now); the query answers the cells in the
/// order of the columns, $1 and $2 the range; totals adds a last line with the sums
/// </summary>
public sealed record PlatformReportSpec(string Title, bool Ranged, bool Totals, ReportColumn[] Columns, string Query);

/// <summary>
/// GET /v1/platform/reports/{name}?from=YYYY-MM&amp;to=YYYY-MM&amp;format=csv: the last 12 months
/// by default, at most 36; format=csv (or Accept: text/csv) answers the CSV
/// </summary>
public sealed class PlatformReport(AppDbContext db, PlatformAuthenticator authenticator) : EndpointWithoutRequest
{
    private const string Z = Insights.Zone;

    private const string Months = $"""
        select generate_series(($1::timestamptz at time zone '{Z}'),
            ($2::timestamptz at time zone '{Z}') - interval '1 month', interval '1 month') as m
        """;

    private static readonly Dictionary<string, PlatformReportSpec> Reports = new()
    {
        ["revenue"] = new("Receita por mês", true, true,
        [
            new("month", "Mês", "month"), new("invoiced", "Faturado", "money"), new("received", "Recebido", "money"),
            new("refunded", "Reembolsado", "money"), new("net", "Líquido", "money"), new("commissions", "Comissões", "money"),
            new("payingCompanies", "Empresas pagantes", "integer"),
        ], $"""
            with months as ({Months})
            select to_char(m, 'YYYY-MM'),
                coalesce((select sum(total) from invoice i where i.status <> 'void'
                    and date_trunc('month', i.period_start at time zone '{Z}') = m), 0),
                coalesce((select sum(paid_amount) from invoice i where date_trunc('month', i.paid_at at time zone '{Z}') = m), 0),
                coalesce((select sum(amount) from invoice_refund r where date_trunc('month', r.created_at at time zone '{Z}') = m), 0),
                coalesce((select sum(paid_amount) from invoice i where date_trunc('month', i.paid_at at time zone '{Z}') = m), 0)
                    - coalesce((select sum(amount) from invoice_refund r where date_trunc('month', r.created_at at time zone '{Z}') = m), 0),
                coalesce((select sum(amount) from partner_commission c where date_trunc('month', c.created_at at time zone '{Z}') = m), 0),
                (select count(distinct company_id) from invoice i where i.paid_amount > 0
                    and date_trunc('month', i.paid_at at time zone '{Z}') = m)
            from months order by m
            """),
        ["mrr"] = new("MRR por mês", true, false,
        [
            new("month", "Mês", "month"), new("mrr", "MRR", "money"), new("companies", "Empresas", "integer"),
            new("averageTicket", "Tíquete médio", "money"),
        ], $"""
            with months as ({Months}),
            paid as (select date_trunc('month', i.period_start at time zone '{Z}') as m, i.company_id,
                i.amount - i.discount as value from invoice i where i.status = 'paid')
            select to_char(months.m, 'YYYY-MM'), coalesce(sum(paid.value), 0), count(distinct paid.company_id),
                coalesce(round(sum(paid.value) / nullif(count(distinct paid.company_id), 0), 2), 0)
            from months left join paid on paid.m = months.m group by months.m order by months.m
            """),
        ["plans"] = new("Por plano", true, true,
        [
            new("plan", "Plano", "text"), new("price", "Preço", "money"), new("trialing", "Em teste", "integer"),
            new("paying", "Pagantes", "integer"), new("readOnly", "Só leitura", "integer"), new("mrr", "MRR", "money"),
            new("received", "Recebido no período", "money"),
        ], $"""
            select p.name, p.price,
                count(s.company_id) filter (where s.status = 'trialing' and s.last_paid_at is null),
                count(s.company_id) filter (where {Insights.Paying}),
                count(s.company_id) filter (where s.status = 'read_only'),
                coalesce(sum({Insights.EffectivePrice}) filter (where {Insights.Paying}), 0),
                coalesce((select sum(i.paid_amount) from invoice i where i.plan_id = p.id and i.paid_at >= $1 and i.paid_at < $2), 0)
            from plan p left join subscription s on s.plan_id = p.id
            group by p.id order by p.active desc, p.sort_order, p.price, p.name
            """),
        ["partners"] = new("Por parceiro", true, true,
        [
            new("partner", "Parceiro", "text"), new("referralCode", "Código", "text"), new("companies", "Empresas", "integer"),
            new("revenue", "Receita líquida das empresas", "money"), new("commissions", "Comissões", "money"),
            new("paidOut", "Repassado", "money"), new("balance", "A pagar (hoje)", "money"),
        ], $"""
            select pp.name, pp.referral_code, (select count(*) from subscription s where s.partner_id = pp.id),
                coalesce((select sum(base) from partner_commission c where c.partner_id = pp.id and c.created_at >= $1 and c.created_at < $2), 0),
                coalesce((select sum(amount) from partner_commission c where c.partner_id = pp.id and c.created_at >= $1 and c.created_at < $2), 0),
                coalesce((select sum(amount) from partner_payout o where o.partner_id = pp.id
                    and o.paid_at >= ($1::timestamptz at time zone '{Z}')::date and o.paid_at < ($2::timestamptz at time zone '{Z}')::date), 0),
                coalesce((select sum(amount) from partner_commission c where c.partner_id = pp.id and c.payout_id is null), 0)
            from platform_partner pp order by 5 desc, pp.name
            """),
        ["overdue"] = new("Inadimplência", false, true,
        [
            new("company", "Empresa", "text"), new("cnpj", "CNPJ", "text"), new("invoice", "Fatura", "integer"),
            new("dueAt", "Vencimento", "instant"), new("days", "Dias em atraso", "integer"), new("total", "Valor", "money"),
            new("subscriptionStatus", "Assinatura", "text"),
        ], $"""
            select i.company_name, i.company_id, i.number, i.due_at,
                (now() at time zone '{Z}')::date - (i.due_at at time zone '{Z}')::date, i.total, coalesce(s.status, '')
            from invoice i left join subscription s on s.company_id = i.company_id
            where i.status = 'open' and i.due_at < now() order by i.due_at, i.number
            """),
        ["cancellations"] = new("Cancelamentos", true, false,
        [
            new("company", "Empresa", "text"), new("cnpj", "CNPJ", "text"), new("at", "Quando", "instant"), new("kind", "Como", "text"),
            new("lastPaidAt", "Último pagamento", "instant"),
        ], """
            select trade_name, company_id, deleted_at, 'Excluída por inatividade',
                (select max(paid_at) from invoice i where i.company_id = d.company_id)
            from company_deletion d where deleted_at >= $1 and deleted_at < $2
            union all
            select c.trade_name, s.company_id, s.updated_at, 'Assinatura cancelada', s.last_paid_at
            from subscription s join company c on c.id = s.company_id
            where s.status = 'canceled' and s.updated_at >= $1 and s.updated_at < $2
            order by 3 desc
            """),
    };

    public override void Configure()
    {
        Get("/v1/platform/reports/{name}");
    }

    /// <summary>The value of a cell in the CSV: decimals with a comma, instants in São Paulo</summary>
    private static string CellText(string kind, JsonNode? value)
    {
        if (value is null)
        {
            return "";
        }
        if (value.GetValueKind() != JsonValueKind.String)
        {
            return value.ToJsonString();
        }
        var text = (string)value!;
        return kind switch
        {
            "money" or "percent" => text.Replace('.', ','),
            "month" when text.Length == 7 => text[5..] + "/" + text[..4],
            "instant" when DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) =>
                Clock.Local(at.ToUniversalTime()).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
            _ => text,
        };
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Operator();
        var name = Route<string>("name", isRequired: false) ?? "";
        if (!Reports.TryGetValue(name, out var report))
        {
            throw Problem.NotFound().ToException();
        }
        var query = HttpContext.Request.Query;
        var to = Insights.ThisMonth();
        if (query["to"].ToString() is { Length: > 0 } until && !Insights.MonthOf(until, out to))
        {
            throw Problem.Invalid("to", "Use AAAA-MM.").ToException();
        }
        var from = Insights.AddMonths(to, -11);
        if (query["from"].ToString() is { Length: > 0 } since && !Insights.MonthOf(since, out from))
        {
            throw Problem.Invalid("from", "Use AAAA-MM.").ToException();
        }
        if (from > to)
        {
            throw Problem.Invalid("from", "O início vem antes do fim.").ToException();
        }
        if (to - from > TimeSpan.FromDays(36 * 31))
        {
            throw Problem.Invalid("from", "No máximo 36 meses.").ToException();
        }
        var rows = await Insights.Rows(db, report.Query, ct, report.Ranged ? [from, Insights.AddMonths(to, 1)] : []);
        var columns = report.Columns;
        var sums = new decimal[columns.Length];
        var items = new List<JsonObject>();
        foreach (var values in rows)
        {
            var row = new JsonObject();
            for (var i = 0; i < columns.Length; i++)
            {
                var value = values[i];
                switch (columns[i].Kind)
                {
                    case "money" or "percent" when value is not null:
                        var amount = Insights.Decimal(value);
                        sums[i] += amount;
                        row[columns[i].Key] = Insights.Money(amount);
                        break;
                    case "integer" when value is not null:
                        var n = Insights.Long(value);
                        sums[i] += n;
                        row[columns[i].Key] = n;
                        break;
                    default:
                        row[columns[i].Key] = value is null ? null : JsonSerializer.SerializeToNode(value, JsonConventions.Options);
                        break;
                }
            }
            items.Add(row);
        }
        JsonObject? totals = null;
        if (report.Totals)
        {
            totals = [];
            for (var i = 0; i < columns.Length; i++)
            {
                totals[columns[i].Key] = columns[i] switch
                {
                    { Kind: "money", Key: not "price" } => Insights.Money(sums[i]),
                    { Kind: "integer", Key: not ("invoice" or "days") } => (long)sums[i],
                    _ => null,
                };
            }
        }
        if (query["format"] == "csv" || HttpContext.Request.Headers.Accept.ToString().Contains("text/csv", StringComparison.Ordinal))
        {
            var csv = Csv.Start();
            Csv.Line(csv, columns.Select(c => c.Label));
            void Write(JsonObject row) => Csv.Line(csv, columns.Select(c => CellText(c.Kind, row[c.Key])));
            items.ForEach(Write);
            if (totals is not null)
            {
                totals[columns[0].Key] = "Total";
                Write(totals);
            }
            HttpContext.Response.Headers.ContentDisposition = $"attachment; filename=\"plataforma-{name}-{Clock.Today():yyyy-MM-dd}.csv\"";
            await Send.StringAsync(csv.ToString(), 200, "text/csv; charset=utf-8", ct);
            return;
        }
        var view = new JsonObject
        {
            ["name"] = name, ["title"] = report.Title,
            ["columns"] = new JsonArray(columns.Select(c => (JsonNode)new JsonObject { ["key"] = c.Key, ["label"] = c.Label, ["type"] = c.Kind })
                .ToArray()),
            ["rows"] = new JsonArray(items.ToArray<JsonNode>()), ["totals"] = totals,
            ["from"] = report.Ranged ? Insights.Text(from) : null, ["to"] = report.Ranged ? Insights.Text(to) : null,
        };
        await Send.OkAsync(view, ct);
    }
}
