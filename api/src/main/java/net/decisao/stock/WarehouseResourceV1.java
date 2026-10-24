package net.decisao.stock;

import java.util.List;

import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import jakarta.ws.rs.Path;
import net.decisao.custom.CustomBaseResource;
import net.decisao.custom.CustomProblem;
import net.decisao.store.Store;

@Path("/v1/warehouses")
@Tag(name = "Warehouse (v1)", description = "Warehouses of the stores")
public class WarehouseResourceV1 extends CustomBaseResource<Warehouse> {

    public WarehouseResourceV1() {
        super(Warehouse.class, "warehouses");
    }

    @Override
    protected List<String> searchFields() {
        return List.of("code", "name");
    }

    // The store exists; a new default replaces the previous one of the store
    @Override
    protected void validate(Warehouse entity, Warehouse existing) {
        if (em().find(Store.class, entity.storeId) == null) {
            throw CustomProblem.validation("storeId", "Loja não encontrada.");
        }
        if (existing != null && existing.isDefault && !entity.isDefault) {
            throw CustomProblem.validation("isDefault", "A loja precisa de um depósito padrão: marque outro como padrão.");
        }
        if (entity.isDefault) {
            for (Warehouse other : em().createQuery("from Warehouse where storeId = :store and isDefault = true",
                    Warehouse.class).setParameter("store", entity.storeId).getResultList()) {
                if (!other.id.equals(entity.id)) {
                    other.isDefault = false;
                }
            }
            // The partial unique index sees the old default unset first
            em().flush();
        }
    }

    // Never the default, nor one with stock; one with movements is kept by the FKs (409)
    @Override
    protected void beforeDelete(Warehouse existing) {
        if (existing.isDefault) {
            throw CustomProblem.conflict("default_warehouse", "O depósito padrão da loja não pode ser excluído.");
        }
        Long withStock = em().createQuery(
                "select count(b) from StockBalance b where b.warehouseId = :id and b.quantity <> 0", Long.class)
                .setParameter("id", existing.id).getSingleResult();
        if (withStock > 0) {
            throw CustomProblem.conflict("warehouse_not_empty", "O depósito ainda tem saldo de estoque.");
        }
    }
}
