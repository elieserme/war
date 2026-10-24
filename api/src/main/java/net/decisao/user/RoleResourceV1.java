package net.decisao.user;

import java.util.Set;
import java.util.TreeSet;

import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import jakarta.inject.Inject;
import jakarta.ws.rs.Path;
import net.decisao.auth.Permission;
import net.decisao.custom.CustomAccess;
import net.decisao.custom.CustomBaseResource;
import net.decisao.custom.CustomProblem;

/**
 * Roles of the company (04 §4): body { code, name, description, permissionCodes[] }.
 * System roles cannot be deleted nor have the code changed, and owner cannot be edited at
 * all (it is granted every permission). The catalog has no roles.trash, so the trash and
 * the restore need roles.delete.
 */
@Path("/v1/roles")
@Tag(name = "Roles (v1)", description = "Roles and their permissions")
public class RoleResourceV1 extends CustomBaseResource<Role> {

    private static final String CODE = "[a-z][a-z0-9_]{1,49}";

    @Inject
    CustomAccess access;

    public RoleResourceV1() {
        super(Role.class, "roles");
    }

    @Override
    protected String trashPermission() {
        return "roles.delete";
    }

    @Override
    protected void validate(Role role, Role existing) {
        if (existing != null && Role.OWNER.equals(existing.code)) {
            throw CustomProblem.conflict("conflict", "O perfil owner não pode ser alterado.");
        }
        if (existing != null && existing.isSystem && !existing.code.equals(role.code)) {
            throw CustomProblem.validation("code", "O código de um perfil de sistema não pode ser alterado.");
        }
        if (role.code == null || !role.code.matches(CODE)) {
            throw CustomProblem.validation("code",
                    "Use de 2 a 50 letras minúsculas, números ou _, começando por uma letra.");
        }
        if (role.name == null || role.name.isBlank()) {
            throw CustomProblem.validation("name", "Informe o nome.");
        }
        role.isSystem = existing != null && existing.isSystem;
        if (role.permissionCodes == null) {
            role.permissionCodes = new java.util.HashSet<>();
        }
        Set<String> unknown = new TreeSet<>(role.permissionCodes);
        if (!unknown.isEmpty()) {
            unknown.removeAll(Permission.<Permission>list("code in ?1", role.permissionCodes).stream()
                    .map(permission -> permission.code).toList());
        }
        if (!unknown.isEmpty()) {
            throw CustomProblem.validation("permissionCodes", "Permissões desconhecidas: " + String.join(", ", unknown));
        }
    }

    @Override
    protected void beforeDelete(Role existing) {
        if (existing.isSystem) {
            throw CustomProblem.conflict("cannot_delete", "Perfis de sistema não podem ser excluídos.");
        }
    }

    @Override
    protected void afterWrite() {
        access.invalidate();
    }
}
