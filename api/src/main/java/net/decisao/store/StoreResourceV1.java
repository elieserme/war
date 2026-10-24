package net.decisao.store;

import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import jakarta.ws.rs.Path;
import net.decisao.auth.Cnpj;
import net.decisao.custom.CustomBaseResource;
import net.decisao.custom.CustomProblem;
import net.decisao.stock.Warehouse;

@Path("/v1/stores")
@Tag(name = "Store (v1)", description = "Store endpoints")
public class StoreResourceV1 extends CustomBaseResource<Store> {

    public StoreResourceV1() {
        super(Store.class, "stores");
    }

    // A branch may have its own CNPJ; when given, it must be valid (numeric or alphanumeric)
    @Override
    protected void validate(Store entity, Store existing) {
        if (entity.cnpj != null && !Cnpj.isValid(entity.cnpj)) {
            throw CustomProblem.validation("cnpj", "CNPJ inválido.");
        }
    }

    // A new or restored store gets its default warehouse (04 §4) when it has none
    @Override
    protected void afterCreate(Store entity) {
        Long warehouses = em().createQuery("select count(w) from Warehouse w where w.storeId = :store", Long.class)
                .setParameter("store", entity.id).getSingleResult();
        if (warehouses > 0) {
            return;
        }
        Warehouse warehouse = new Warehouse();
        warehouse.storeId = entity.id;
        warehouse.code = nextWarehouseCode();
        warehouse.name = "Principal";
        warehouse.isDefault = true;
        em().persist(warehouse);
    }

    // The warehouses go with the store, when they never had stock (the FKs keep the others: 409)
    @Override
    protected void beforeDelete(Store existing) {
        for (Warehouse warehouse : em().createQuery("from Warehouse where storeId = :store", Warehouse.class)
                .setParameter("store", existing.id).getResultList()) {
            em().remove(warehouse);
        }
    }

    // D01, D02, ...: the first code no warehouse uses
    private String nextWarehouseCode() {
        for (int n = 1;; n++) {
            String code = String.format("D%02d", n);
            Long used = em().createQuery("select count(w) from Warehouse w where w.code = :code", Long.class)
                    .setParameter("code", code).getSingleResult();
            if (used == 0) {
                return code;
            }
        }
    }
}
