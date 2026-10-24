package net.decisao.report;

import java.math.BigDecimal;
import java.time.LocalDate;
import java.time.temporal.ChronoUnit;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

import net.decisao.finance.Finance;
import net.decisao.util.CustomEnums;

/**
 * Overdue by range (04 §12.2): by partner, the balance of the installments past due today
 * in the ranges 1–30, 31–60, 61–90 and over 90 days.
 */
final class AgingReport extends Report {

    static final List<String> RANGES = List.of("days30", "days60", "days90", "over90");

    AgingReport() {
        super("aging", "Vencidos por faixa", "Saldo vencido por parceiro, por dias de atraso", "vencidos-por-faixa",
                "reports.financial", false,
                List.of(Column.text("partner", "Parceiro"), Column.money("days30", "1–30 dias"),
                        Column.money("days60", "31–60 dias"), Column.money("days90", "61–90 dias"),
                        Column.money("over90", "Mais de 90"), Column.money("total", "Total")),
                new Param("kind", "Tipo", P_ENUM, true, null, List.of("receivable", "payable")));
    }

    @Override
    public Data query(Context context) {
        String kind = context.string("kind");
        LocalDate today = Finance.today();
        context.filter("Tipo", CustomEnums.label("financialTitleKind", kind));
        context.filter("Posição em", ReportCsv.DAY.format(today));
        Map<String, Map<String, Object>> partners = new LinkedHashMap<>();
        for (Object[] each : context.em().createQuery("select coalesce(p.name, 'Sem parceiro'), i.dueDate,"
                + " i.amount - i.paidAmount from FinancialTitle t join t.installments i"
                + " left join Partner p on p.id = t.partnerId where t.kind = :kind and i.status in ('open', 'partial')"
                + " and i.dueDate < :today", Object[].class)
                .setParameter("kind", kind).setParameter("today", today).getResultList()) {
            long days = ChronoUnit.DAYS.between((LocalDate) each[1], today);
            String range = days <= 30 ? "days30" : days <= 60 ? "days60" : days <= 90 ? "days90" : "over90";
            BigDecimal remaining = (BigDecimal) each[2];
            Map<String, Object> row = partners.computeIfAbsent((String) each[0], name -> {
                Map<String, Object> created = row("partner", name, "total", BigDecimal.ZERO.setScale(2));
                RANGES.forEach(key -> created.put(key, BigDecimal.ZERO.setScale(2)));
                return created;
            });
            row.put(range, ((BigDecimal) row.get(range)).add(remaining));
            row.put("total", ((BigDecimal) row.get("total")).add(remaining));
        }
        List<Map<String, Object>> rows = new ArrayList<>(partners.values());
        rows.sort(Comparator.comparing((Map<String, Object> row) -> (BigDecimal) row.get("total")).reversed());
        return new Data(columns(), rows);
    }
}
