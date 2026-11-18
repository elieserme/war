using Decisao.Api.Common;
using Decisao.Api.Common.Problems;
using Decisao.Api.Features.CashSessions;
using static Decisao.Api.Features.Reports.ReportCatalog;

namespace Decisao.Api.Features.Reports;

/// <summary>The reports of titles, cash flow, income statement, aging and the cash session</summary>
public static class FinancialReports
{
    /// <summary>
    /// The installments due in the period with partner, document, amount, paid and balance,
    /// grouped by status with their subtotals. The cancelled ones only when asked for
    /// </summary>
    public static async Task<ReportData> Titles(ReportContext c)
    {
        string? kind = c.String("kind"), status = c.String("status");
        c.Filter("Tipo", Label("financialTitleKind", kind));
        c.Filter("Situação", Label("financialInstallmentStatus", status));
        c.Filter("Parceiro", await c.NameOf("partner", "partnerId"));
        var sql = c.Sql("""
            select i.status, i.due_date, p.name, t.code, i.installment_number, i.installments_count,
            t.document_number, t.description, i.amount, i.paid_amount from financial_title t
            join financial_installment i on i.title_id = t.id left join partner p on p.id = t.partner_id
            where t.tenant_id = $1
            """);
        sql.And("t.kind = ?", kind).And("i.due_date >= ?", c.Date("dateFrom")).And("i.due_date <= ?", c.Date("dateTo"))
            .And("i.status = ?", status).When(status is null, "i.status <> 'cancelled'").And("t.partner_id = ?", c.Uuid("partnerId"))
            .Push("""
                 order by case i.status when 'open' then 0 when 'partial' then 1 when 'paid' then 2 else 3 end,
                i.due_date, t.number, i.installment_number
                """);
        var rows = (await c.Rows(sql)).Select(each =>
        {
            decimal amount = Cells.Dec(each[8]), paid = Cells.Dec(each[9]);
            var remaining = (string?)each[0] == "cancelled" ? 0.00m : amount - paid;
            return ReportRow.Of("group", LabelOf("financialInstallmentStatus", each[0]), "dueDate", each[1], "partner", each[2],
                "code", $"{Cells.Text(each[3])} {Cells.Text(each[4])}/{Cells.Text(each[5])}", "document", each[6],
                "description", each[7], "amount", amount, "paid", paid, "remaining", remaining);
        }).ToList();
        return new ReportData(c.Columns, rows);
    }

    private static ReportSql Transactions(this ReportSql sql, Guid? account) =>
        sql.And("t.account_id = ?", account).When(account is null, "t.kind <> 'transfer'");

    private sealed class Flows
    {
        public decimal In { get; set; } = 0.00m;
        public decimal Out { get; set; } = 0.00m;
    }

    /// <summary>
    /// Money in and out by day and the accumulated balance from the balance before the period.
    /// realized takes the transactions; projected adds, from today on, the balances of the open
    /// installments by their due dates. Without an account, the transfers between accounts are
    /// left out (they cancel each other)
    /// </summary>
    public static async Task<ReportData> CashFlow(ReportContext c)
    {
        var account = c.Uuid("accountId");
        var projected = c.StringOr("mode", "") == "projected";
        c.Filter("Conta", await c.NameOf("financial_account", "accountId"));
        c.Filter("Modo", projected ? "projetado" : "realizado");
        DateOnly from = c.Date("dateFrom") ?? Clock.Today(), to = c.Date("dateTo") ?? Clock.Today();
        var opening = Cells.Dec(await c.Scalar(c.Sql("select coalesce(sum(a.opening_balance), 0) from financial_account a where a.tenant_id = $1")
            .And("a.id = ?", account)));
        var before = c.Sql("""
            select coalesce(sum(case when t.direction = 'credit' then t.amount else -t.amount end), 0)
            from financial_transaction t where t.tenant_id = $1
            """).Transactions(account).And("t.transaction_date < ?", from);
        opening += Cells.Dec(await c.Scalar(before));
        var days = new SortedDictionary<DateOnly, Flows>();
        void Add(DateOnly day, decimal inflow, decimal outflow)
        {
            if (!days.TryGetValue(day, out var f))
            {
                days[day] = f = new Flows();
            }
            f.In += inflow;
            f.Out += outflow;
        }
        var period = c.Sql("""
            select t.transaction_date, sum(case when t.direction = 'credit' then t.amount else 0 end),
            sum(case when t.direction = 'debit' then t.amount else 0 end) from financial_transaction t
            where t.tenant_id = $1
            """).Transactions(account).And("t.transaction_date >= ?", from).And("t.transaction_date <= ?", to)
            .Push(" group by t.transaction_date");
        foreach (var each in await c.Rows(period))
        {
            if (each[0] is DateOnly d)
            {
                Add(d, Cells.Dec(each[1]), Cells.Dec(each[2]));
            }
        }
        var today = Clock.Today();
        if (projected && to >= today)
        {
            var start = today > from ? today : from;
            var open = c.Sql("""
                select i.due_date, t.kind, sum(i.amount - i.paid_amount) from financial_title t
                join financial_installment i on i.title_id = t.id where t.tenant_id = $1
                and i.status in ('open', 'partial')
                """).And("i.due_date >= ?", start).And("i.due_date <= ?", to).Push(" group by i.due_date, t.kind");
            foreach (var each in await c.Rows(open))
            {
                if (each[0] is not DateOnly d)
                {
                    continue;
                }
                if ((string?)each[1] == "receivable")
                {
                    Add(d, Cells.Dec(each[2]), 0m);
                }
                else
                {
                    Add(d, 0m, Cells.Dec(each[2]));
                }
            }
            c.Filter("Previsto", "parcelas em aberto a partir de " + Cells.Day(start));
        }
        var balance = opening;
        var rows = new List<ReportRow>();
        foreach (var (d, f) in days)
        {
            var net = f.In - f.Out;
            balance += net;
            rows.Add(ReportRow.Of("date", d, "inflow", f.In, "outflow", f.Out, "net", net, "balance", balance));
        }
        return new ReportData(c.Columns, rows, ["Saldo inicial: " + Cells.Brl(opening), "Saldo final: " + Cells.Brl(balance)]);
    }

    /// <summary>The groups in the order of the statement, with their label</summary>
    private static readonly (string Group, string Label)[] Groups =
    [
        ("gross_revenue", "Receita bruta"),
        ("deductions", "(−) Deduções"),
        ("cogs", "(−) Custo das mercadorias"),
        ("operating_expenses", "(−) Despesas operacionais"),
        ("financial_income", "(+) Receitas financeiras"),
        ("financial_expenses", "(−) Despesas financeiras"),
        ("other", "(±) Outras receitas e despesas"),
    ];

    private static object? PercentOf(decimal amount, decimal gross) => gross == 0 ? null : Cells.PercentOf(amount, gross);

    private static ReportRow DreLine(string label, decimal amount, decimal gross) =>
        ReportRow.Of("line", label, "amount", amount, "percent", PercentOf(amount, gross));

    /// <summary>
    /// The simplified income statement, by competence: the titles not cancelled whose
    /// competence (or issue) date is in the period, plus the transactions with a category that
    /// do not settle a title (manual ones, card fees), each by its category's dre_group.
    /// Expenses come negative; the percentages are over the gross revenue
    /// </summary>
    public static async Task<ReportData> Dre(ReportContext c)
    {
        var month = c.Date("month");
        DateOnly? from = c.Date("dateFrom"), to = c.Date("dateTo");
        if (month is { } m)
        {
            from = m;
            to = m.AddMonths(1).AddDays(-1);
        }
        if (from is not { } start || to is not { } end)
        {
            throw Problem.Invalid("month", "Informe o mês ou o período (dateFrom e dateTo).").ToException();
        }
        if (month is { } shown)
        {
            c.Filter("Mês", shown.ToString("MM/yyyy"));
        }
        var categories = await c.Rows(c.Sql("""
            select id, code, name, kind, dre_group from financial_category
            where tenant_id = $1 and parent_id is not null order by code
            """));
        // The amount of each category, positive in its own sense (income in, expense out)
        var amounts = new Dictionary<Guid, decimal>();
        var titles = c.Sql("""
            select category_id, sum(total_amount) from financial_title where tenant_id = $1
            and status <> 'cancelled' and coalesce(competence_date, issue_date) between
            """).Push(" ").Value(start).Push(" and ").Value(end).Push(" group by category_id");
        foreach (var each in await c.Rows(titles))
        {
            if (Cells.Uuid(each[0]) is { } id)
            {
                amounts[id] = amounts.GetValueOrDefault(id) + Cells.Dec(each[1]);
            }
        }
        var moves = c.Sql("""
            select t.category_id, c.kind, sum(case when t.direction = 'credit' then t.amount else -t.amount end)
            from financial_transaction t join financial_category c on c.id = t.category_id
            where t.tenant_id = $1 and t.kind <> 'settlement'
            and not exists (select 1 from financial_transaction r where r.tenant_id = $1 and r.id = t.reversal_of and r.kind = 'settlement')
            and t.transaction_date between
            """).Push(" ").Value(start).Push(" and ").Value(end).Push(" group by t.category_id, c.kind");
        foreach (var each in await c.Rows(moves))
        {
            if (Cells.Uuid(each[0]) is { } id)
            {
                var signed = Cells.Dec(each[2]);
                amounts[id] = amounts.GetValueOrDefault(id) + ((string?)each[1] != "income" ? -signed : signed);
            }
        }
        var totals = Groups.ToDictionary(g => g.Group, _ => 0.00m);
        var lines = Groups.ToDictionary(g => g.Group, _ => new List<ReportRow>());
        foreach (var category in categories)
        {
            if (Cells.Uuid(category[0]) is not { } id || !amounts.TryGetValue(id, out var amount) || amount == 0)
            {
                continue;
            }
            var group = Groups.Any(g => g.Group == (string?)category[4]) ? (string)category[4]! : "other";
            var value = (string?)category[3] != "income" ? -amount : amount;
            totals[group] += value;
            lines[group].Add(ReportRow.Of("line", $"    {Cells.Text(category[1])} {Cells.Text(category[2])}", "amount", value));
        }
        var gross = totals["gross_revenue"];
        var rows = new List<ReportRow>();
        var result = 0.00m;
        foreach (var (group, label) in Groups)
        {
            rows.Add(DreLine(label, totals[group], gross));
            foreach (var each in lines[group])
            {
                each["percent"] = PercentOf(Cells.Dec(each["amount"]), gross);
                rows.Add(each);
            }
            result += totals[group];
            switch (group)
            {
                case "deductions":
                    rows.Add(DreLine("= Receita líquida", result, gross));
                    break;
                case "cogs":
                    rows.Add(DreLine("= Lucro bruto", result, gross));
                    break;
                case "operating_expenses":
                    rows.Add(DreLine("= Resultado operacional", result, gross));
                    break;
            }
        }
        rows.Add(DreLine("= Resultado líquido", result, gross));
        return new ReportData(c.Columns, rows);
    }

    private static readonly string[] Ranges = ["days30", "days60", "days90", "over90"];

    /// <summary>By partner, the balance of the installments past due today in the ranges 1–30, 31–60, 61–90 and over 90 days</summary>
    public static async Task<ReportData> Aging(ReportContext c)
    {
        var kind = c.StringOr("kind", "receivable");
        var today = Clock.Today();
        c.Filter("Tipo", Label("financialTitleKind", kind));
        c.Filter("Posição em", Cells.Day(today));
        var sql = c.Sql("""
            select coalesce(p.name, 'Sem parceiro'), i.due_date, i.amount - i.paid_amount from financial_title t
            join financial_installment i on i.title_id = t.id left join partner p on p.id = t.partner_id
            where t.tenant_id = $1 and i.status in ('open', 'partial') and t.kind =
            """).Push(" ").Value(kind).Push(" and i.due_date < ").Value(today);
        var partners = new List<ReportRow>();
        var index = new Dictionary<string, ReportRow>();
        foreach (var each in await c.Rows(sql))
        {
            var due = each[1] is DateOnly d ? d : today;
            var late = today.DayNumber - due.DayNumber;
            var bucket = late <= 30 ? "days30" : late <= 60 ? "days60" : late <= 90 ? "days90" : "over90";
            var remaining = Cells.Dec(each[2]);
            var name = Cells.Text(each[0]);
            if (!index.TryGetValue(name, out var row))
            {
                row = ReportRow.Of("partner", name, "total", 0.00m);
                foreach (var key in Ranges)
                {
                    row[key] = 0.00m;
                }
                index[name] = row;
                partners.Add(row);
            }
            row[bucket] = Cells.Dec(row[bucket]) + remaining;
            row["total"] = Cells.Dec(row["total"]) + remaining;
        }
        return new ReportData(c.Columns, partners.OrderByDescending(r => Cells.Dec(r["total"])).ToList());
    }

    /// <summary>
    /// The sales of a session by payment method, and the opening, withdrawals, supplies,
    /// expected, declared and difference. The operator of the session, or whoever has
    /// cash_sessions.read_all
    /// </summary>
    public static async Task<ReportData> CashSession(ReportContext c)
    {
        var session = await CashSessions.CashSessions.Find(c.Db, c.Caller, c.Uuid("sessionId")!.Value, c.Cancellation);
        var summary = await CashSessions.CashSessions.SummaryOf(c.Db, session);
        c.Filter("Operador", await c.UserName(session.OperatorId));
        c.Filter("Aberto em", Cells.Text(session.OpenedAt));
        c.Filter("Fechado em", session.ClosedAt is { } closed ? Cells.Text(closed) : "em aberto");
        var rows = summary.Methods.Select(m => ReportRow.Of("method", m.Name, "amount", m.Amount)).ToList();
        var notes = new List<string>
        {
            "Abertura: " + Cells.Brl(summary.OpeningAmount),
            "Vendas em dinheiro: " + Cells.Brl(summary.CashSales),
            "Suprimentos: " + Cells.Brl(summary.Supplies),
            "Sangrias: " + Cells.Brl(summary.Withdrawals),
            "Esperado em dinheiro: " + Cells.Brl(summary.Expected),
        };
        if (session.ClosingAmountDeclared is { } declared)
        {
            notes.Add("Declarado: " + Cells.Brl(declared));
            notes.Add("Diferença: " + Cells.Brl(session.Difference ?? 0));
        }
        return new ReportData(c.Columns, rows, notes);
    }
}
