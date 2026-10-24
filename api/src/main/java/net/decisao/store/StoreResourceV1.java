package net.decisao.store;

import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import jakarta.ws.rs.Path;
import net.decisao.auth.Cnpj;
import net.decisao.custom.CustomBaseResource;
import net.decisao.custom.CustomProblem;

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

}
