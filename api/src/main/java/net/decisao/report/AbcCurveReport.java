package net.decisao.report;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;

import net.decisao.category.Categories;
import net.decisao.category.ProductCategory;
import net.decisao.custom.CustomProblem;
import net.decisao.custom.CustomWhere;
import net.decisao.store.Store;

/**
 * ABC curve (04 §12.3): the products of the completed sales of the period by the
 * criterion, each with its share and the accumulated one, classified A up to thresholdA,
 * B up to thresholdB and C after. The percentages are calculated here, with 2 places; the
 * last product takes the rounding so the accumulated closes at 100,00%.
 */
final class AbcCurveReport extends Report {

    static final BigDecimal HUNDRED = BigDecimal.valueOf(100);

    record Sold(UUID productId, String sku, String name, BigDecimal quantity, BigDecimal revenue, BigDecimal margin) {

        BigDecimal by(String criterion) {
            return switch (criterion) {
                case "quantity" -> quantity;
                case "margin" -> margin;
                default -> revenue;
            };
        }
    }

    AbcCurveReport() {
        super("abc-curve", "Curva ABC", "Produtos por faturamento, quantidade ou margem, nas classes A, B e C",
                "curva-abc", "reports.sales", true,
                List.of(Column.of("rank", "#", INTEGER), Column.text("sku", "SKU"), Column.text("name", "Produto"),
                        Column.summed("quantity", "Quantidade", QUANTITY), Column.money("revenue", "Faturamento"),
                        Column.money("margin", "Margem"), Column.of("percent", "%", PERCENT),
                        Column.of("cumulative", "% acumulado", PERCENT), Column.text("abcClass", "Classe")),
                Param.required("dateFrom", "De", P_DATE), Param.required("dateTo", "Até", P_DATE),
                Param.choice("criterion", "Critério", "revenue", "revenue", "quantity", "margin"),
                Param.of("storeId", "Loja", P_UUID), Param.of("categoryId", "Categoria", P_UUID),
                Param.decimal("thresholdA", "Limite A (%)", "80"), Param.decimal("thresholdB", "Limite B (%)", "95"),
                Param.flag("includeZero", "Incluir sem venda", false));
    }

    @Override
    public Data query(Context context) {
        String criterion = context.string("criterion");
        boolean cost = context.can("products.view_cost");
        if ("margin".equals(criterion) && !cost) {
            throw CustomProblem.forbidden("forbidden", "Permissão necessária: products.view_cost");
        }
        BigDecimal limitA = context.decimal("thresholdA");
        BigDecimal limitB = context.decimal("thresholdB");
        if (limitA.signum() <= 0 || limitA.compareTo(limitB) > 0 || limitB.compareTo(HUNDRED) > 0) {
            throw CustomProblem.validation("thresholdB", "Use 0 < thresholdA ≤ thresholdB ≤ 100.");
        }
        context.filter("Critério", switch (criterion) {
            case "quantity" -> "quantidade";
            case "margin" -> "margem";
            default -> "faturamento";
        });
        context.filter("Loja", context.nameOf(Store.class, "storeId", "name"));
        context.filter("Categoria", context.nameOf(ProductCategory.class, "categoryId", "name"));
        context.filter("Classes", "A até " + limitA.stripTrailingZeros().toPlainString() + "%, B até "
                + limitB.stripTrailingZeros().toPlainString() + "%");

        List<Sold> sold = sold(context);
        sold.sort(Comparator.comparing((Sold each) -> each.by(criterion)).reversed()
                .thenComparing(Comparator.comparing(Sold::quantity).reversed())
                .thenComparing(Sold::name, String.CASE_INSENSITIVE_ORDER));
        BigDecimal total = sold.stream().map(each -> each.by(criterion)).reduce(BigDecimal.ZERO, BigDecimal::add);

        List<Map<String, Object>> rows = new ArrayList<>();
        // The classes in their order, for the summary
        Map<String, int[]> counts = new LinkedHashMap<>();
        Map<String, BigDecimal> values = new HashMap<>();
        for (String abc : List.of("A", "B", "C")) {
            counts.put(abc, new int[1]);
            values.put(abc, BigDecimal.ZERO);
        }
        // The last product with a value takes the rounding (the ones without sale stay at zero)
        int last = sold.size() - 1;
        while (last > 0 && sold.get(last).by(criterion).signum() == 0) {
            last--;
        }
        BigDecimal cumulative = BigDecimal.ZERO;
        for (int i = 0; i < sold.size(); i++) {
            Sold each = sold.get(i);
            BigDecimal value = each.by(criterion);
            BigDecimal percent;
            if (total.signum() == 0 || i > last) {
                percent = BigDecimal.ZERO.setScale(2);
            } else if (i == last) {
                percent = HUNDRED.setScale(2).subtract(cumulative);
            } else {
                percent = value.multiply(HUNDRED).divide(total, 2, RoundingMode.HALF_UP);
            }
            cumulative = cumulative.add(percent);
            String abc = value.signum() == 0 ? "C"
                    : i == 0 || cumulative.compareTo(limitA) <= 0 ? "A"
                            : cumulative.compareTo(limitB) <= 0 ? "B" : "C";
            counts.get(abc)[0]++;
            values.merge(abc, value, BigDecimal::add);
            Map<String, Object> row = row("rank", (long) i + 1, "sku", each.sku(), "name", each.name(), "quantity",
                    each.quantity(), "revenue", each.revenue(), "percent", percent, "cumulative", cumulative,
                    "abcClass", abc);
            if (cost) {
                row.put("margin", each.margin());
            }
            rows.add(row);
        }
        List<String> notes = new ArrayList<>();
        if (!sold.isEmpty()) {
            for (String abc : counts.keySet()) {
                int count = counts.get(abc)[0];
                notes.add("Classe " + abc + ": " + count + (count == 1 ? " produto" : " produtos") + " ("
                        + percent(BigDecimal.valueOf(count), BigDecimal.valueOf(sold.size())) + " dos itens, "
                        + percent(values.get(abc), total) + " do valor)");
            }
        }
        return new Data(cost ? columns() : without(Set.of("margin")), rows, notes);
    }

    private static String percent(BigDecimal part, BigDecimal whole) {
        BigDecimal value = whole.signum() == 0 ? BigDecimal.ZERO.setScale(2)
                : part.multiply(HUNDRED).divide(whole, 2, RoundingMode.HALF_UP);
        return value.toPlainString().replace('.', ',') + "%";
    }

    // Each product sold in the period: quantity, net revenue (less the apportioned discount) and margin
    private static List<Sold> sold(Context context) {
        UUID category = context.uuid("categoryId");
        List<UUID> categories = category == null ? null : Categories.withSubcategories(context.em(), category);
        CustomWhere where = new CustomWhere()
                .and("o.storeId = :store", "store", context.uuid("storeId"))
                .and("p.categoryId in :categories", "categories", categories)
                .and("o.completedAt >= :start", "start", context.start())
                .and("o.completedAt < :end", "end", context.end());
        Map<UUID, Sold> sold = new LinkedHashMap<>();
        for (Object[] each : where.query(context.em(), "select p.id, p.sku, p.name, sum(i.quantity),"
                + " sum(i.total - i.apportionedDiscount), sum(i.total - i.apportionedDiscount - i.quantity * i.unitCost)"
                + " from SalesOrder o join o.items i join Product p on p.id = i.productId"
                + " where o.status = 'completed'" + where + " group by p.id, p.sku, p.name", Object[].class)
                .getResultList()) {
            sold.put((UUID) each[0], new Sold((UUID) each[0], (String) each[1], (String) each[2],
                    (BigDecimal) each[3], (BigDecimal) each[4],
                    ((BigDecimal) each[5]).setScale(2, RoundingMode.HALF_UP)));
        }
        if (context.flag("includeZero")) {
            CustomWhere products = new CustomWhere().and("p.categoryId in :categories", "categories", categories);
            for (Object[] each : products.query(context.em(), "select p.id, p.sku, p.name from Product p"
                    + " where p.active = true" + products, Object[].class).getResultList()) {
                sold.putIfAbsent((UUID) each[0], new Sold((UUID) each[0], (String) each[1], (String) each[2],
                        BigDecimal.ZERO, BigDecimal.ZERO, BigDecimal.ZERO));
            }
        }
        return new ArrayList<>(sold.values());
    }
}
