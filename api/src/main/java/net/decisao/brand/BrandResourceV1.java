package net.decisao.brand;

import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import jakarta.ws.rs.Path;
import net.decisao.custom.CustomBaseResource;

@Path("/v1/brands")
@Tag(name = "Brand (v1)", description = "Brand endpoints")
public class BrandResourceV1 extends CustomBaseResource<Brand> {

    public BrandResourceV1() {
        super(Brand.class, "brands");
    }

}
