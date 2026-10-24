package net.decisao.report;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;

import net.decisao.custom.CustomWhere;
import net.decisao.user.Membership;

/**
 * Commissions (04 §12.2): of the sellers, over the net items of their completed sales
 * (the item's percentage, or the member's when the item has none); of the technicians,
 * over the service items of the orders delivered, with the member's percentage. Without
 * sales.view_all, only the user's own.
 */
final class CommissionsReport extends Report {

    static final BigDecimal HUNDRED = BigDecimal.valueOf(100);

    static final class Line {
        final String person;
        final String role;
        final java.util.Set<UUID> documents = new java.util.HashSet<>();
        BigDecimal base = BigDecimal.ZERO;
        BigDecimal commission = BigDecimal.ZERO;

        Line(String person, String role) {
            this.person = person;
            this.role = role;
        }
    }

    CommissionsReport() {
        super("commissions", "Comissões", "Comissões de vendedores e técnicos no período", "comissoes",
                "reports.sales", false,
                List.of(Column.text("person", "Nome"), Column.text("role", "Função"),
                        Column.summed("documents", "Documentos", INTEGER), Column.money("base", "Base"),
                        Column.of("percent", "% médio", PERCENT), Column.money("commission", "Comissão")),
                Param.required("dateFrom", "De", P_DATE), Param.required("dateTo", "Até", P_DATE),
                Param.of("userId", "Vendedor ou técnico", P_UUID));
    }

    @Override
    public Data query(Context context) {
        Sales.Names names = new Sales.Names(context);
        UUID person = context.can(Sales.VIEW_ALL) ? context.uuid("userId") : context.userId();
        context.filter("Pessoa", names.of(context.uuid("userId")));
        Map<UUID, BigDecimal> percents = new HashMap<>();
        for (Membership member : context.em().createQuery("from Membership", Membership.class).getResultList()) {
            percents.put(member.userId, member.commissionPercent);
        }
        Map<String, Line> lines = new LinkedHashMap<>();

        CustomWhere sales = new CustomWhere()
                .and("o.completedAt >= :start", "start", context.start())
                .and("o.completedAt < :end", "end", context.end())
                .and("o.sellerId = :person", "person", person);
        for (Object[] each : sales.query(context.em(), "select o.sellerId, o.id, i.total - i.apportionedDiscount,"
                + " i.commissionPercent from SalesOrder o join o.items i where o.status = 'completed'"
                + " and o.sellerId is not null" + sales, Object[].class).getResultList()) {
            UUID seller = (UUID) each[0];
            BigDecimal percent = ((BigDecimal) each[3]).signum() > 0 ? (BigDecimal) each[3]
                    : percents.getOrDefault(seller, BigDecimal.ZERO);
            add(lines.computeIfAbsent("seller/" + seller, key -> new Line(names.of(seller), "Vendedor")),
                    (UUID) each[1], (BigDecimal) each[2], percent);
        }

        CustomWhere services = new CustomWhere()
                .and("o.deliveredAt >= :start", "start", context.start())
                .and("o.deliveredAt < :end", "end", context.end())
                .and("coalesce(i.technicianId, o.technicianId) = :person", "person", person);
        for (Object[] each : services.query(context.em(), "select coalesce(i.technicianId, o.technicianId), o.id,"
                + " i.total from ServiceOrder o join o.items i where o.status = 'delivered' and i.kind = 'service'"
                + " and coalesce(i.technicianId, o.technicianId) is not null" + services, Object[].class)
                .getResultList()) {
            UUID technician = (UUID) each[0];
            add(lines.computeIfAbsent("technician/" + technician, key -> new Line(names.of(technician), "Técnico")),
                    (UUID) each[1], (BigDecimal) each[2], percents.getOrDefault(technician, BigDecimal.ZERO));
        }

        List<Map<String, Object>> rows = new ArrayList<>();
        lines.values().stream().sorted(java.util.Comparator.comparing((Line line) -> line.person)
                .thenComparing(line -> line.role)).forEach(line -> {
                    BigDecimal commission = line.commission.setScale(2, RoundingMode.HALF_UP);
                    rows.add(row("person", line.person, "role", line.role, "documents", (long) line.documents.size(),
                            "base", line.base, "percent", line.base.signum() == 0 ? null
                                    : commission.multiply(HUNDRED).divide(line.base, 2, RoundingMode.HALF_UP),
                            "commission", commission));
                });
        return new Data(columns(), rows);
    }

    private static void add(Line line, UUID document, BigDecimal base, BigDecimal percent) {
        line.documents.add(document);
        line.base = line.base.add(base);
        line.commission = line.commission.add(base.multiply(percent).divide(HUNDRED, 6, RoundingMode.HALF_UP));
    }
}
