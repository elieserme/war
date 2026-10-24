package net.decisao.user;

import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import io.quarkus.panache.common.Sort;
import io.quarkus.runtime.annotations.RegisterForReflection;
import io.quarkus.security.Authenticated;
import io.quarkus.security.identity.SecurityIdentity;
import io.smallrye.common.annotation.RunOnVirtualThread;
import jakarta.inject.Inject;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.Produces;
import jakarta.ws.rs.core.MediaType;
import net.decisao.auth.Permission;
import net.decisao.custom.CustomPermissions;

// The catalog of permissions grouped by module (04 §4), to build roles
@Path("/v1/permissions")
@Tag(name = "Permissions (v1)", description = "Catalog of permissions")
@Authenticated
@RunOnVirtualThread
@Produces(MediaType.APPLICATION_JSON)
public class PermissionResourceV1 {

    @Inject
    SecurityIdentity identity;

    @RegisterForReflection
    public record PermissionView(String code, String description) {
    }

    @RegisterForReflection
    public record ModuleView(String module, List<PermissionView> permissions) {
    }

    @GET
    public List<ModuleView> list() {
        CustomPermissions.require(identity, "roles.read");
        Map<String, List<PermissionView>> modules = new LinkedHashMap<>();
        for (Permission permission : Permission.<Permission>listAll(Sort.by("module").and("code"))) {
            modules.computeIfAbsent(permission.module, module -> new java.util.ArrayList<>())
                    .add(new PermissionView(permission.code, permission.description));
        }
        return modules.entrySet().stream().map(entry -> new ModuleView(entry.getKey(), entry.getValue())).toList();
    }
}
