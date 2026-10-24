package net.decisao.report;

import java.math.BigDecimal;
import java.time.Instant;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;

import net.decisao.custom.CustomWhere;
import net.decisao.product.Product;
import net.decisao.stock.StockMovement;
import net.decisao.stock.Warehouse;
import net.decisao.util.CustomEnums;

/**
 * Stock movements, the kardex (04 §12.2): by product and warehouse, the balance before
 * the period, each movement with its document and the balance after it, and the balance
 * at the end.
 */
final class StockMovementsReport extends Report {

    static final Set<String> COST = Set.of("averageCost");

    // The document of each source type, by its code
    static final Map<String, String> DOCUMENTS = Map.of("sales_order", "SalesOrder", "purchase_receipt",
            "PurchaseReceipt", "service_order", "ServiceOrder", "stock_transfer", "StockTransfer", "inventory_count",
            "InventoryCount");

    StockMovementsReport() {
        super("stock-movements", "Movimentação de estoque (kardex)", "Saldo inicial, movimentos e saldo final",
                "movimentacao-de-estoque", "reports.stock", true,
                List.of(Column.of("occurredAt", "Data", DATETIME), Column.text("reason", "Motivo"),
                        Column.text("document", "Documento"), Column.text("notes", "Observação"),
                        Column.of("in", "Entrada", QUANTITY), Column.of("out", "Saída", QUANTITY),
                        Column.of("balance", "Saldo", QUANTITY), Column.of("averageCost", "Custo médio", MONEY)),
                Param.of("productId", "Produto", P_UUID), Param.of("warehouseId", "Depósito", P_UUID),
                Param.required("dateFrom", "De", P_DATE), Param.required("dateTo", "Até", P_DATE),
                new Param("reason", "Motivo", P_ENUM, false, null, CustomEnums.ALL.get("stockMovementReason").stream()
                        .map(CustomEnums.Option::value).toList()));
    }

    @Override
    public boolean grouped() {
        return true;
    }

    @Override
    public String groupLabel() {
        return "Produto · depósito";
    }

    @Override
    public Data query(Context context) {
        context.filter("Produto", context.nameOf(Product.class, "productId", "name"));
        context.filter("Depósito", context.nameOf(Warehouse.class, "warehouseId", "name"));
        context.filter("Motivo", CustomEnums.label("stockMovementReason", context.string("reason")));
        Instant start = context.start();
        Instant end = context.end();
        boolean cost = context.can("products.view_cost");

        CustomWhere where = new CustomWhere()
                .and("m.productId = :product", "product", context.uuid("productId"))
                .and("m.warehouseId = :warehouse", "warehouse", context.uuid("warehouseId"))
                .and("m.reason = :reason", "reason", context.string("reason"))
                .and("m.occurredAt >= :start", "start", start)
                .and("m.occurredAt < :end", "end", end);
        List<Object[]> found = where.query(context.em(), "select m, p.sku, p.name, w.name from StockMovement m"
                + " join Product p on p.id = m.productId join Warehouse w on w.id = m.warehouseId where 1 = 1" + where
                + " order by p.name, w.name, m.occurredAt, m.id", Object[].class).getResultList();
        Map<String, String> documents = documents(context, found);
        Map<String, BigDecimal> opening = opening(context, start);

        List<Map<String, Object>> rows = new ArrayList<>();
        String group = null;
        Map<String, Object> last = null;
        for (Object[] each : found) {
            StockMovement movement = (StockMovement) each[0];
            String key = movement.productId + "/" + movement.warehouseId;
            String label = each[1] + " — " + each[2] + " · " + each[3];
            if (!label.equals(group)) {
                closing(rows, last);
                group = label;
                rows.add(row("group", label, "reason", "Saldo inicial", "balance",
                        opening.getOrDefault(key, BigDecimal.ZERO)));
            }
            boolean in = StockMovement.IN.equals(movement.direction);
            last = row("group", label, "occurredAt", movement.occurredAt, "reason",
                    CustomEnums.label("stockMovementReason", movement.reason), "document",
                    documents.get(movement.sourceType + "/" + movement.sourceId), "notes", movement.notes,
                    "in", in ? movement.quantity : null, "out", in ? null : movement.quantity, "balance",
                    movement.balanceAfter);
            if (cost) {
                last.put("averageCost", movement.averageCostAfter);
            }
            rows.add(last);
        }
        closing(rows, last);
        return new Data(cost ? columns() : without(COST), rows);
    }

    private static void closing(List<Map<String, Object>> rows, Map<String, Object> last) {
        if (last != null) {
            rows.add(row("group", last.get("group"), "reason", "Saldo final", "balance", last.get("balance")));
        }
    }

    // The balance of each product in each warehouse before the period: the one after its last movement
    @SuppressWarnings("unchecked")
    private static Map<String, BigDecimal> opening(Context context, Instant start) {
        StringBuilder sql = new StringBuilder("select distinct on (product_id, warehouse_id) product_id,"
                + " warehouse_id, balance_after from stock_movement where occurred_at < :start");
        Map<String, Object> parameters = new HashMap<>(Map.of("start", start));
        if (context.uuid("productId") != null) {
            sql.append(" and product_id = :product");
            parameters.put("product", context.uuid("productId"));
        }
        if (context.uuid("warehouseId") != null) {
            sql.append(" and warehouse_id = :warehouse");
            parameters.put("warehouse", context.uuid("warehouseId"));
        }
        sql.append(" order by product_id, warehouse_id, occurred_at desc, id desc");
        var query = context.em().createNativeQuery(sql.toString(), Object[].class);
        parameters.forEach(query::setParameter);
        Map<String, BigDecimal> opening = new HashMap<>();
        for (Object[] row : (List<Object[]>) query.getResultList()) {
            opening.put(row[0] + "/" + row[1], (BigDecimal) row[2]);
        }
        return opening;
    }

    // The codes of the documents of the movements, as "sales_order/<id>" → "PV-000012"
    private static Map<String, String> documents(Context context, List<Object[]> found) {
        Map<String, List<UUID>> ids = new LinkedHashMap<>();
        for (Object[] each : found) {
            StockMovement movement = (StockMovement) each[0];
            if (movement.sourceId != null && DOCUMENTS.containsKey(movement.sourceType)) {
                ids.computeIfAbsent(movement.sourceType, type -> new ArrayList<>()).add(movement.sourceId);
            }
        }
        Map<String, String> codes = new HashMap<>();
        ids.forEach((type, list) -> context.em().createQuery("select id, code from " + DOCUMENTS.get(type)
                + " where id in :ids", Object[].class).setParameter("ids", list).getResultList()
                .forEach(row -> codes.put(type + "/" + row[0], (String) row[1])));
        return codes;
    }
}
