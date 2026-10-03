package net.decisao.color;

import java.util.UUID;
import io.smallrye.common.annotation.RunOnVirtualThread;
import io.quarkus.hibernate.orm.rest.data.panache.PanacheEntityResource;
import io.quarkus.rest.data.panache.ResourceProperties;
import jakarta.annotation.security.RolesAllowed;

@ResourceProperties(path = "/v1/color")
@RolesAllowed({ "ADMIN", "USER" })
@RunOnVirtualThread
public interface ColorResourceV1 extends PanacheEntityResource<Color, UUID> {

}