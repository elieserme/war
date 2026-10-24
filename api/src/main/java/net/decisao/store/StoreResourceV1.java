package net.decisao.store;

import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import jakarta.ws.rs.Path;
import net.decisao.custom.CustomBaseResource;

@Path("/v1/stores")
@Tag(name = "Store (v1)", description = "Store endpoints")
public class StoreResourceV1 extends CustomBaseResource<Store> {

    public StoreResourceV1() {
        super(Store.class, "stores");
    }

}
