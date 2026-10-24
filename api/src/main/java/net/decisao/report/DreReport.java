package net.decisao.report;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.time.LocalDate;
import java.time.YearMonth;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;

import net.decisao.custom.CustomProblem;

/**
 * Simplified income statement (04 §12.2), by competence: the titles not cancelled whose
 * competence (or issue) date is in the period, plus the transactions with a category that
 * do not settle a title (manual ones, card fees), each by its category's dre_group. Expenses come negative;
 * the percentages are over the gross revenue.
 */
final class DreReport extends Report {

    static final BigDecimal HUNDRED = BigDecimal.valueOf(100);

    // The groups in the order of the statement, with their label
    static final Map<String, String> GROUPS = new LinkedHashMap<>();

    static {
        GROUPS.put("gross_revenue", "Receita bruta");
        GROUPS.put("deductions", "(−) Deduções");
        GROUPS.put("cogs", "(−) Custo das mercadorias");
        GROUPS.put("operating_expenses", "(−) Despesas operacionais");
        GROUPS.put("financial_income", "(+) Receitas financeiras");
        GROUPS.put("financial_expenses", "(−) Despesas financeiras");
        GROUPS.put("other", "(±) Outras receitas e despesas");
    }

    record Category(UUID id, String code, String name, String kind, String group) {
    }

    DreReport() {
        super("dre", "DRE simplificado", "Demonstração do resultado por competência", "dre", "reports.financial",
                false,
                List.of(Column.text("line", "Conta"), Column.of("amount", "Valor", MONEY),
                        Column.of("percent", "% da receita", PERCENT)),
                Param.of("month", "Mês", P_MONTH), Param.of("dateFrom", "De", P_DATE), Param.of("dateTo", "Até", P_DATE));
    }

    @Override
    public Data query(Context context) {
        YearMonth month = context.month("month");
        LocalDate from = month != null ? month.atDay(1) : context.date("dateFrom");
        LocalDate to = month != null ? month.atEndOfMonth() : context.date("dateTo");
        if (from == null || to == null) {
            throw CustomProblem.validation("month", "Informe o mês ou o período (dateFrom e dateTo).");
        }
        if (month != null) {
            context.filter("Mês", String.format("%02d/%d", month.getMonthValue(), month.getYear()));
        }

        Map<UUID, Category> categories = new LinkedHashMap<>();
        for (Object[] each : context.em().createQuery("select id, code, name, kind, dreGroup from FinancialCategory"
                + " where parentId is not null order by code", Object[].class).getResultList()) {
            String group = each[4] == null || !GROUPS.containsKey(each[4]) ? "other" : (String) each[4];
            categories.put((UUID) each[0], new Category((UUID) each[0], (String) each[1], (String) each[2],
                    (String) each[3], group));
        }
        // The amount of each category, positive in its own sense (income in, expense out)
        Map<UUID, BigDecimal> amounts = new LinkedHashMap<>();
        for (Object[] each : context.em().createQuery("select t.categoryId, sum(t.totalAmount) from FinancialTitle t"
                + " where t.status <> 'cancelled' and coalesce(t.competenceDate, t.issueDate) between :from and :to"
                + " group by t.categoryId", Object[].class).setParameter("from", from).setParameter("to", to)
                .getResultList()) {
            amounts.merge((UUID) each[0], (BigDecimal) each[1], BigDecimal::add);
        }
        for (Object[] each : context.em().createQuery("select t.categoryId, c.kind, sum(case when t.direction ="
                + " 'credit' then t.amount else -t.amount end) from FinancialTransaction t, FinancialCategory c"
                + " where c.id = t.categoryId and t.kind <> 'settlement' and not exists (select 1 from"
                + " FinancialTransaction r where r.id = t.reversalOf and r.kind = 'settlement')"
                + " and t.transactionDate between :from and :to group by t.categoryId, c.kind", Object[].class)
                .setParameter("from", from).setParameter("to", to).getResultList()) {
            BigDecimal signed = (BigDecimal) each[2];
            amounts.merge((UUID) each[0], "income".equals(each[1]) ? signed : signed.negate(), BigDecimal::add);
        }

        Map<String, BigDecimal> totals = new LinkedHashMap<>();
        Map<String, List<Map<String, Object>>> lines = new LinkedHashMap<>();
        GROUPS.keySet().forEach(group -> {
            totals.put(group, BigDecimal.ZERO.setScale(2));
            lines.put(group, new ArrayList<>());
        });
        for (Category category : categories.values()) {
            BigDecimal amount = amounts.get(category.id());
            if (amount == null || amount.signum() == 0) {
                continue;
            }
            BigDecimal value = "income".equals(category.kind()) ? amount : amount.negate();
            totals.merge(category.group(), value, BigDecimal::add);
            lines.get(category.group()).add(row("line", "    " + category.code() + " " + category.name(), "amount",
                    value));
        }
        BigDecimal gross = totals.get("gross_revenue");
        List<Map<String, Object>> rows = new ArrayList<>();
        BigDecimal result = BigDecimal.ZERO.setScale(2);
        for (String group : GROUPS.keySet()) {
            rows.add(line(GROUPS.get(group), totals.get(group), gross));
            lines.get(group).forEach(each -> {
                each.put("percent", percent((BigDecimal) each.get("amount"), gross));
                rows.add(each);
            });
            result = result.add(totals.get(group));
            switch (group) {
                case "deductions" -> rows.add(line("= Receita líquida", result, gross));
                case "cogs" -> rows.add(line("= Lucro bruto", result, gross));
                case "operating_expenses" -> rows.add(line("= Resultado operacional", result, gross));
                default -> {
                }
            }
        }
        rows.add(line("= Resultado líquido", result, gross));
        return new Data(columns(), rows);
    }

    private static Map<String, Object> line(String label, BigDecimal amount, BigDecimal gross) {
        return row("line", label, "amount", amount, "percent", percent(amount, gross));
    }

    private static BigDecimal percent(BigDecimal amount, BigDecimal gross) {
        return gross.signum() == 0 ? null : amount.multiply(HUNDRED).divide(gross, 2, RoundingMode.HALF_UP);
    }
}
