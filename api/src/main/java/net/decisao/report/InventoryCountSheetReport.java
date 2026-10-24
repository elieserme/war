package net.decisao.report;

import java.util.ArrayList;
import java.util.List;
import java.util.Map;

import io.quarkus.security.identity.SecurityIdentity;
import jakarta.ws.rs.NotFoundException;
import net.decisao.stock.InventoryCount;
import net.decisao.stock.Warehouse;

/**
 * Count sheet (04 §12.2): the items of an inventory with a blank space for the quantity
 * counted by hand. The expected quantity is not printed, so the count is blind.
 */
final class InventoryCountSheetReport extends Report {

    InventoryCountSheetReport() {
        super("inventory-count-sheet", "Folha de contagem", "Itens do inventário para a contagem manual",
                "folha-de-contagem", "stock.inventory", false,
                List.of(Column.text("sku", "SKU"), Column.text("barcode", "Código de barras"),
                        Column.text("name", "Produto"), Column.text("unit", "Un."),
                        Column.text("location", "Localização"), Column.text("counted", "Contado")),
                Param.required("countId", "Inventário", P_UUID));
    }

    @Override
    public boolean allowed(SecurityIdentity identity) {
        return identity.hasRole("stock.inventory");
    }

    @Override
    public Data query(Context context) {
        InventoryCount count = context.em().find(InventoryCount.class, context.uuid("countId"));
        if (count == null) {
            throw new NotFoundException();
        }
        Warehouse warehouse = context.em().find(Warehouse.class, count.warehouseId);
        context.filter("Inventário", count.code);
        context.filter("Depósito", warehouse == null ? null : warehouse.name);
        List<Map<String, Object>> rows = new ArrayList<>();
        for (Object[] each : context.em().createQuery("select p.sku, p.barcode, p.name, u.code, p.location"
                + " from InventoryCount c join c.items i join Product p on p.id = i.productId"
                + " left join Unit u on u.id = p.unitId where c.id = :id order by p.location nulls last, p.name",
                Object[].class).setParameter("id", count.id).getResultList()) {
            rows.add(row("sku", each[0], "barcode", each[1], "name", each[2], "unit", each[3], "location", each[4],
                    "counted", "_______________"));
        }
        return new Data(columns(), rows);
    }
}
