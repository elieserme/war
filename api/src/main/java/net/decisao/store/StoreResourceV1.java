package net.decisao.store;

import java.util.UUID;
import io.smallrye.common.annotation.RunOnVirtualThread;
import io.quarkus.hibernate.orm.rest.data.panache.PanacheEntityResource;
import io.quarkus.rest.data.panache.ResourceProperties;
import jakarta.annotation.security.RolesAllowed;

@ResourceProperties(path = "/v1/store")
@RolesAllowed({ "ADMIN", "USER" })
@RunOnVirtualThread
public interface StoreResourceV1 extends PanacheEntityResource<Store, UUID> {

}