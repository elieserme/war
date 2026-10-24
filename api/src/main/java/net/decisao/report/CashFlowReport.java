package net.decisao.report;

import java.math.BigDecimal;
import java.time.LocalDate;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.TreeMap;
import java.util.UUID;

import net.decisao.custom.CustomWhere;
import net.decisao.finance.Finance;
import net.decisao.finance.FinancialAccount;

/**
 * Cash flow (04 §12.2): money in and out by day and the accumulated balance from the
 * balance before the period. realized takes the transactions; projected adds, from
 * today on, the balances of the open installments by their due dates. Without an
 * account, the transfers between accounts are left out (they cancel each other).
 */
final class CashFlowReport extends Report {

    CashFlowReport() {
        super("cash-flow", "Fluxo de caixa", "Entradas, saídas e saldo por dia", "fluxo-de-caixa",
                "reports.financial", false,
                List.of(Column.of("date", "Data", DATE), Column.money("inflow", "Entradas"),
                        Column.money("outflow", "Saídas"), Column.money("net", "Resultado"),
                        Column.of("balance", "Saldo", MONEY)),
                Param.required("dateFrom", "De", P_DATE), Param.required("dateTo", "Até", P_DATE),
                Param.of("accountId", "Conta", P_UUID), Param.choice("mode", "Modo", "realized", "realized",
                        "projected"));
    }

    @Override
    public Data query(Context context) {
        UUID account = context.uuid("accountId");
        boolean projected = "projected".equals(context.string("mode"));
        context.filter("Conta", context.nameOf(FinancialAccount.class, "accountId", "name"));
        context.filter("Modo", projected ? "projetado" : "realizado");
        LocalDate from = context.date("dateFrom");
        LocalDate to = context.date("dateTo");

        CustomWhere accounts = new CustomWhere().and("a.id = :account", "account", account);
        BigDecimal opening = accounts.query(context.em(), "select coalesce(sum(a.openingBalance), 0)"
                + " from FinancialAccount a where 1 = 1" + accounts, BigDecimal.class).getSingleResult();
        CustomWhere before = transactions(account).and("t.transactionDate < :from", "from", from);
        opening = opening.add(before.query(context.em(), "select coalesce(sum(case when t.direction = 'credit'"
                + " then t.amount else -t.amount end), 0) from FinancialTransaction t where 1 = 1" + before,
                BigDecimal.class).getSingleResult());

        // inflow, outflow of each day
        TreeMap<LocalDate, BigDecimal[]> days = new TreeMap<>();
        CustomWhere period = transactions(account).and("t.transactionDate >= :from", "from", from)
                .and("t.transactionDate <= :to", "to", to);
        for (Object[] each : period.query(context.em(), "select t.transactionDate,"
                + " sum(case when t.direction = 'credit' then t.amount else 0 end),"
                + " sum(case when t.direction = 'debit' then t.amount else 0 end)"
                + " from FinancialTransaction t where 1 = 1" + period + " group by t.transactionDate", Object[].class)
                .getResultList()) {
            add(days, (LocalDate) each[0], (BigDecimal) each[1], (BigDecimal) each[2]);
        }
        LocalDate today = Finance.today();
        if (projected && !to.isBefore(today)) {
            LocalDate start = from.isAfter(today) ? from : today;
            for (Object[] each : context.em().createQuery("select i.dueDate, t.kind, sum(i.amount - i.paidAmount)"
                    + " from FinancialTitle t join t.installments i where i.status in ('open', 'partial')"
                    + " and i.dueDate >= :start and i.dueDate <= :to group by i.dueDate, t.kind", Object[].class)
                    .setParameter("start", start).setParameter("to", to).getResultList()) {
                BigDecimal amount = (BigDecimal) each[2];
                boolean in = "receivable".equals(each[1]);
                add(days, (LocalDate) each[0], in ? amount : BigDecimal.ZERO, in ? BigDecimal.ZERO : amount);
            }
            context.filter("Previsto", "parcelas em aberto a partir de " + ReportCsv.DAY.format(start));
        }

        List<Map<String, Object>> rows = new ArrayList<>();
        BigDecimal balance = opening;
        for (Map.Entry<LocalDate, BigDecimal[]> day : days.entrySet()) {
            BigDecimal net = day.getValue()[0].subtract(day.getValue()[1]);
            balance = balance.add(net);
            rows.add(row("date", day.getKey(), "inflow", day.getValue()[0], "outflow", day.getValue()[1], "net", net,
                    "balance", balance));
        }
        return new Data(columns(), rows, List.of("Saldo inicial: " + ReportCsv.money(opening),
                "Saldo final: " + ReportCsv.money(balance)));
    }

    private static CustomWhere transactions(UUID account) {
        return new CustomWhere().and("t.accountId = :account", "account", account)
                .and(account == null, "t.kind <> 'transfer'");
    }

    private static void add(Map<LocalDate, BigDecimal[]> days, LocalDate day, BigDecimal in, BigDecimal out) {
        BigDecimal[] totals = days.computeIfAbsent(day, ignored -> new BigDecimal[] { BigDecimal.ZERO.setScale(2),
                BigDecimal.ZERO.setScale(2) });
        totals[0] = totals[0].add(in);
        totals[1] = totals[1].add(out);
    }
}
