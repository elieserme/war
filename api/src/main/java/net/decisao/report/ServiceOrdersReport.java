package net.decisao.report;

import java.math.BigDecimal;
import java.time.Duration;
import java.time.Instant;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;

import net.decisao.custom.CustomWhere;
import net.decisao.util.CustomEnums;

/**
 * Service orders (04 §12.2): the orders opened in the period by status, with their totals;
 * the mean time from opening to completion and the revenue of the delivered ones. Without
 * service_orders.view_all, only the technician's own orders.
 */
final class ServiceOrdersReport extends Report {

    ServiceOrdersReport() {
        super("service-orders", "Ordens de serviço", "OS por situação, tempo médio e faturamento",
                "ordens-de-servico", "reports.sales", false,
                List.of(Column.text("status", "Situação"), Column.summed("count", "Quantidade", INTEGER),
                        Column.money("total", "Valor")),
                Param.required("dateFrom", "De", P_DATE), Param.required("dateTo", "Até", P_DATE),
                Param.of("technicianId", "Técnico", P_UUID));
    }

    @Override
    public Data query(Context context) {
        Sales.Names names = new Sales.Names(context);
        context.filter("Técnico", names.of(context.uuid("technicianId")));
        UUID technician = context.can("service_orders.view_all") ? context.uuid("technicianId") : context.userId();
        CustomWhere where = new CustomWhere()
                .and("o.openedAt >= :start", "start", context.start())
                .and("o.openedAt < :end", "end", context.end())
                .and("o.technicianId = :technician", "technician", technician);
        Map<String, Object[]> byStatus = new LinkedHashMap<>();
        CustomEnums.ALL.get("serviceOrderStatus")
                .forEach(option -> byStatus.put(option.value(), new Object[] { 0L, BigDecimal.ZERO }));
        Duration time = Duration.ZERO;
        long timed = 0;
        BigDecimal revenue = BigDecimal.ZERO;
        long delivered = 0;
        for (Object[] each : where.query(context.em(), "select o.status, o.total, o.openedAt, o.completedAt"
                + " from ServiceOrder o where 1 = 1" + where, Object[].class).getResultList()) {
            Object[] line = byStatus.get((String) each[0]);
            line[0] = (Long) line[0] + 1;
            line[1] = ((BigDecimal) line[1]).add((BigDecimal) each[1]);
            if (each[3] != null) {
                time = time.plus(Duration.between((Instant) each[2], (Instant) each[3]));
                timed++;
            }
            if ("delivered".equals(each[0])) {
                revenue = revenue.add((BigDecimal) each[1]);
                delivered++;
            }
        }
        List<Map<String, Object>> rows = new ArrayList<>();
        byStatus.forEach((status, line) -> {
            if ((Long) line[0] > 0) {
                rows.add(row("status", CustomEnums.label("serviceOrderStatus", status), "count", line[0], "total",
                        line[1]));
            }
        });
        List<String> notes = new ArrayList<>();
        if (timed > 0) {
            notes.add("Tempo médio de atendimento (abertura à conclusão): " + duration(time.dividedBy(timed)) + " em "
                    + timed + (timed == 1 ? " OS concluída" : " OS concluídas"));
        }
        notes.add("Faturamento das entregues: " + ReportCsv.money(revenue) + " em " + delivered + " OS");
        return new Data(columns(), rows, notes);
    }

    private static String duration(Duration duration) {
        long hours = duration.toHours();
        return hours >= 24 ? hours / 24 + " d " + hours % 24 + " h" : hours + " h " + duration.toMinutesPart() + " min";
    }
}
