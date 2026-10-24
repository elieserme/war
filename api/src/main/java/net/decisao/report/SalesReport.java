package net.decisao.report;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.time.LocalDate;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;

import net.decisao.custom.CustomWhere;
import net.decisao.finance.Finance;
import net.decisao.store.Store;

/**
 * Sales (04 §12.2): the completed sales of the period aggregated by day, product,
 * category, seller, customer or payment method, with quantity, total, cost and margin.
 * Without sales.view_all, only the user's own sales.
 */
final class SalesReport extends Report {

    static final Set<String> COST = Set.of("cost", "margin", "marginPercent");

    // What a line adds up
    static final class Line {
        final String label;
        final Object order;
        long count;
        BigDecimal quantity;
        BigDecimal total = BigDecimal.ZERO;
        BigDecimal cost;

        Line(String label, Object order) {
            this.label = label;
            this.order = order;
        }
    }

    SalesReport() {
        super("sales", "Vendas", "Vendas concluídas agregadas por dia, produto, vendedor e outros", "vendas",
                "reports.sales", true,
                List.of(Column.text("label", "Descrição"), Column.summed("count", "Vendas", INTEGER),
                        Column.of("quantity", "Quantidade", QUANTITY), Column.money("total", "Total"),
                        Column.money("cost", "Custo"), Column.money("margin", "Margem"),
                        Column.of("marginPercent", "Margem %", PERCENT)),
                Param.required("dateFrom", "De", P_DATE), Param.required("dateTo", "Até", P_DATE),
                Param.choice("groupBy", "Agrupar por", "day", "day", "product", "category", "seller", "customer",
                        "payment_method"),
                Param.of("storeId", "Loja", P_UUID));
    }

    @Override
    public Data query(Context context) {
        String groupBy = context.string("groupBy");
        context.filter("Agrupamento", switch (groupBy) {
            case "product" -> "produto";
            case "category" -> "categoria";
            case "seller" -> "vendedor";
            case "customer" -> "cliente";
            case "payment_method" -> "forma de pagamento";
            default -> "dia";
        });
        context.filter("Loja", context.nameOf(Store.class, "storeId", "name"));
        boolean cost = context.can("products.view_cost") && !"payment_method".equals(groupBy);
        CustomWhere where = Sales.where(context);

        Map<Object, Line> lines = new LinkedHashMap<>();
        switch (groupBy) {
            case "product", "category" -> {
                String key = "product".equals(groupBy) ? "p.id, p.sku || ' — ' || p.name"
                        : "c.id, coalesce(c.name, 'Sem categoria')";
                for (Object[] each : where.query(context.em(), "select " + key + ", count(distinct o.id),"
                        + " sum(i.quantity), sum(i.total - i.apportionedDiscount), sum(i.quantity * i.unitCost)"
                        + " from SalesOrder o join o.items i join Product p on p.id = i.productId"
                        + " left join ProductCategory c on c.id = p.categoryId where o.status = 'completed'" + where
                        + " group by " + key, Object[].class).getResultList()) {
                    Line line = new Line((String) each[1], null);
                    line.count = (Long) each[2];
                    line.quantity = (BigDecimal) each[3];
                    line.total = (BigDecimal) each[4];
                    line.cost = ((BigDecimal) each[5]).setScale(2, RoundingMode.HALF_UP);
                    lines.put(each[0] == null ? "none" : each[0], line);
                }
            }
            case "payment_method" -> {
                for (Object[] each : where.query(context.em(), "select m.id, m.name, count(distinct o.id),"
                        + " sum(pay.amount) from SalesOrder o join o.payments pay, PaymentMethod m"
                        + " where m.id = pay.paymentMethodId and o.status = 'completed'" + where
                        + " group by m.id, m.name", Object[].class).getResultList()) {
                    Line line = new Line((String) each[1], null);
                    line.count = (Long) each[2];
                    line.total = (BigDecimal) each[3];
                    lines.put(each[0], line);
                }
            }
            default -> {
                for (Object[] each : where.query(context.em(), "select o.completedAt, o.sellerId, o.customerName,"
                        + " o.total, o.totalCost from SalesOrder o where o.status = 'completed'" + where,
                        Object[].class).getResultList()) {
                    LocalDate day = ((java.time.Instant) each[0]).atZone(Finance.ZONE).toLocalDate();
                    Object key = switch (groupBy) {
                        case "seller" -> each[1] == null ? "none" : each[1];
                        case "customer" -> each[2] == null ? "none" : each[2];
                        default -> day;
                    };
                    Line line = lines.computeIfAbsent(key, ignored -> new Line(switch (groupBy) {
                        case "seller" -> each[1] == null ? "Sem vendedor" : Sales.userName(context, each[1]);
                        case "customer" -> each[2] == null ? "Consumidor final" : (String) each[2];
                        default -> ReportCsv.DAY.format(day);
                    }, day));
                    line.count++;
                    line.total = line.total.add((BigDecimal) each[3]);
                    line.cost = (line.cost == null ? BigDecimal.ZERO : line.cost).add((BigDecimal) each[4]);
                }
            }
        }
        List<Line> sorted = new ArrayList<>(lines.values());
        sorted.sort("day".equals(groupBy) ? Comparator.comparing(line -> (LocalDate) line.order)
                : Comparator.comparing((Line line) -> line.total).reversed());
        List<Map<String, Object>> rows = new ArrayList<>();
        for (Line line : sorted) {
            Map<String, Object> row = row("label", line.label, "count", line.count, "quantity", line.quantity,
                    "total", line.total);
            if (cost && line.cost != null) {
                BigDecimal margin = line.total.subtract(line.cost);
                row.put("cost", line.cost);
                row.put("margin", margin);
                row.put("marginPercent", line.total.signum() == 0 ? null
                        : margin.multiply(BigDecimal.valueOf(100)).divide(line.total, 2, RoundingMode.HALF_UP));
            }
            rows.add(row);
        }
        List<Column> columns = new ArrayList<>(cost ? columns() : without(COST));
        columns.set(0, Column.text("label", switch (groupBy) {
            case "product" -> "Produto";
            case "category" -> "Categoria";
            case "seller" -> "Vendedor";
            case "customer" -> "Cliente";
            case "payment_method" -> "Forma de pagamento";
            default -> "Dia";
        }));
        return new Data(columns, rows);
    }
}
