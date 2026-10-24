package net.decisao.report;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.UUID;

import io.quarkus.security.identity.SecurityIdentity;
import net.decisao.category.Categories;
import net.decisao.category.ProductCategory;
import net.decisao.custom.CustomWhere;
import net.decisao.stock.Warehouse;

/**
 * Stock valuation (04 §12.2): quantity × average cost by product, with subtotals by
 * category and the total. Being all cost, it needs products.view_cost too.
 */
final class StockValuationReport extends Report {

    StockValuationReport() {
        super("stock-valuation", "Valorização do estoque", "Estoque ao custo médio, por categoria",
                "valorizacao-do-estoque", "reports.stock", false,
                List.of(Column.text("sku", "SKU"), Column.text("name", "Produto"), Column.text("unit", "Un."),
                        Column.of("quantity", "Quantidade", QUANTITY), Column.of("averageCost", "Custo médio", MONEY),
                        Column.money("total", "Total")),
                Param.of("warehouseId", "Depósito", P_UUID), Param.of("categoryId", "Categoria", P_UUID));
    }

    @Override
    public boolean allowed(SecurityIdentity identity) {
        return super.allowed(identity) && identity.hasRole("products.view_cost");
    }

    @Override
    public boolean grouped() {
        return true;
    }

    @Override
    public String groupLabel() {
        return "Categoria";
    }

    @Override
    public Data query(Context context) {
        context.filter("Depósito", context.nameOf(Warehouse.class, "warehouseId", "name"));
        context.filter("Categoria", context.nameOf(ProductCategory.class, "categoryId", "name"));
        UUID category = context.uuid("categoryId");
        CustomWhere where = new CustomWhere()
                .and("b.warehouseId = :warehouse", "warehouse", context.uuid("warehouseId"))
                .and("p.categoryId in :categories", "categories",
                        category == null ? null : Categories.withSubcategories(context.em(), category));
        List<Map<String, Object>> rows = new ArrayList<>();
        // The cost of each warehouse's balance, so a product in two warehouses has their mean
        for (Object[] each : where.query(context.em(), "select c.name, p.sku, p.name, u.code, sum(b.quantity),"
                + " sum(b.quantity * b.averageCost) from StockBalance b join Product p on p.id = b.productId"
                + " left join ProductCategory c on c.id = p.categoryId left join Unit u on u.id = p.unitId"
                + " where b.quantity > 0" + where + " group by c.name, p.id, p.sku, p.name, u.code"
                + " order by c.name nulls last, p.name", Object[].class).getResultList()) {
            BigDecimal quantity = (BigDecimal) each[4];
            BigDecimal total = ((BigDecimal) each[5]).setScale(2, RoundingMode.HALF_UP);
            rows.add(row("group", each[0] == null ? "Sem categoria" : each[0], "sku", each[1], "name", each[2],
                    "unit", each[3], "quantity", quantity, "averageCost",
                    total.divide(quantity, 4, RoundingMode.HALF_UP), "total", total));
        }
        return new Data(columns(), rows);
    }
}
