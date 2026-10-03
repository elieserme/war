package net.decisao.brand;

import java.util.UUID;
import io.smallrye.common.annotation.RunOnVirtualThread;
import io.quarkus.hibernate.orm.rest.data.panache.PanacheEntityResource;
import io.quarkus.rest.data.panache.ResourceProperties;
import jakarta.annotation.security.RolesAllowed;

@ResourceProperties(path = "/v1/brand")
@RolesAllowed({ "ADMIN", "USER" })
@RunOnVirtualThread
public interface BrandResourceV1 extends PanacheEntityResource<Brand, UUID> {

}