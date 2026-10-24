package net.decisao.report;

import java.math.BigDecimal;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;

import net.decisao.custom.CustomWhere;
import net.decisao.stock.Warehouse;

/**
 * Low stock (04 §12.2): the products whose available quantity is below the minimum, with
 * the suggested purchase up to the maximum (or the minimum, without one).
 */
final class LowStockReport extends Report {

    LowStockReport() {
        super("low-stock", "Estoque baixo", "Abaixo do mínimo, com sugestão de compra", "estoque-baixo",
                "reports.stock", false,
                List.of(Column.text("sku", "SKU"), Column.text("name", "Produto"), Column.text("unit", "Un."),
                        Column.of("available", "Disponível", QUANTITY), Column.of("minStock", "Mínimo", QUANTITY),
                        Column.of("maxStock", "Máximo", QUANTITY), Column.of("suggestion", "Comprar", QUANTITY)),
                Param.of("warehouseId", "Depósito", P_UUID));
    }

    @Override
    public Data query(Context context) {
        context.filter("Depósito", context.nameOf(Warehouse.class, "warehouseId", "name"));
        CustomWhere where = new CustomWhere().and("b.warehouseId = :warehouse", "warehouse",
                context.uuid("warehouseId"));
        List<Map<String, Object>> rows = new ArrayList<>();
        // Products without a balance have nothing available
        for (Object[] each : where.query(context.em(), "select p.sku, p.name, u.code, p.minStock, p.maxStock,"
                + " coalesce((select sum(b.quantity - b.reservedQuantity) from StockBalance b"
                + " where b.productId = p.id" + where + "), 0) from Product p left join Unit u on u.id = p.unitId"
                + " where p.active = true and p.controlsStock = true and p.kind = 'product' and p.minStock > 0"
                + " order by p.name", Object[].class).getResultList()) {
            BigDecimal min = (BigDecimal) each[3];
            BigDecimal available = (BigDecimal) each[5];
            if (available.compareTo(min) >= 0) {
                continue;
            }
            BigDecimal target = each[4] != null ? (BigDecimal) each[4] : min;
            rows.add(row("sku", each[0], "name", each[1], "unit", each[2], "available", available, "minStock", min,
                    "maxStock", each[4], "suggestion", target.subtract(available).max(BigDecimal.ZERO)));
        }
        return new Data(columns(), rows);
    }
}
