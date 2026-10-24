package net.decisao.report;

import java.math.BigDecimal;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.UUID;

import net.decisao.category.Categories;
import net.decisao.category.ProductCategory;
import net.decisao.custom.CustomWhere;
import net.decisao.stock.Warehouse;

/**
 * Stock position (04 §12.2): by product and warehouse, the physical, reserved and
 * available quantities against the minimum.
 */
final class StockPositionReport extends Report {

    StockPositionReport() {
        super("stock-position", "Posição de estoque", "Físico, reservado e disponível por depósito",
                "posicao-de-estoque", "reports.stock", true,
                List.of(Column.text("sku", "SKU"), Column.text("name", "Produto"), Column.text("unit", "Un."),
                        Column.text("warehouse", "Depósito"), Column.of("quantity", "Físico", QUANTITY),
                        Column.of("reserved", "Reservado", QUANTITY), Column.of("available", "Disponível", QUANTITY),
                        Column.of("minStock", "Mínimo", QUANTITY), Column.text("location", "Localização")),
                Param.of("warehouseId", "Depósito", P_UUID), Param.of("categoryId", "Categoria", P_UUID),
                Param.flag("nonZero", "Sem saldo zero", true), Param.flag("belowMin", "Abaixo do mínimo", false));
    }

    @Override
    public Data query(Context context) {
        context.filter("Depósito", context.nameOf(Warehouse.class, "warehouseId", "name"));
        context.filter("Categoria", context.nameOf(ProductCategory.class, "categoryId", "name"));
        if (context.flag("belowMin")) {
            context.filter("Situação", "abaixo do mínimo");
        }
        UUID category = context.uuid("categoryId");
        CustomWhere where = new CustomWhere()
                .and("b.warehouseId = :warehouse", "warehouse", context.uuid("warehouseId"))
                .and("p.categoryId in :categories", "categories",
                        category == null ? null : Categories.withSubcategories(context.em(), category))
                .and(context.flag("nonZero"), "b.quantity <> 0")
                .and(context.flag("belowMin"), "p.minStock > 0 and b.quantity - b.reservedQuantity < p.minStock");
        List<Map<String, Object>> rows = new ArrayList<>();
        for (Object[] each : where.query(context.em(), "select p.sku, p.name, u.code, w.name, b.quantity,"
                + " b.reservedQuantity, p.minStock, p.location from StockBalance b join Product p on p.id = b.productId"
                + " join Warehouse w on w.id = b.warehouseId left join Unit u on u.id = p.unitId where 1 = 1" + where
                + " order by p.name, w.name", Object[].class).getResultList()) {
            BigDecimal quantity = (BigDecimal) each[4];
            BigDecimal reserved = (BigDecimal) each[5];
            rows.add(row("sku", each[0], "name", each[1], "unit", each[2], "warehouse", each[3], "quantity", quantity,
                    "reserved", reserved, "available", quantity.subtract(reserved), "minStock", each[6], "location",
                    each[7]));
        }
        return new Data(columns(), rows);
    }
}
