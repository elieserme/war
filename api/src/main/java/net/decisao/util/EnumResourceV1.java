package net.decisao.util;

import java.util.List;
import java.util.Map;

import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import io.quarkus.security.Authenticated;
import io.smallrye.common.annotation.RunOnVirtualThread;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.Produces;
import jakarta.ws.rs.core.MediaType;

@Path("/v1/enums")
@Tag(name = "Enums (v1)", description = "Enumerated values with their labels")
@Authenticated
@RunOnVirtualThread
@Produces(MediaType.APPLICATION_JSON)
public class EnumResourceV1 {

    @GET
    @Operation(summary = "Enums", description = "Every enum of the API: { name: [{ value, label }] }")
    public Map<String, List<CustomEnums.Option>> all() {
        return CustomEnums.ALL;
    }
}
